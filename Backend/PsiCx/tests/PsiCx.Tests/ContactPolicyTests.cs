using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Infrastructure.Postgres;
using PsiCx.Rules;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

/// <summary>Survey contact policy, the acceptance list of Survey-Contact-Policy-Backend-Spec.md part A section 9.</summary>
public class ContactPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 8, 0, 0, TimeSpan.Zero);
    private static readonly ContactPolicy P = ContactPolicyRules.Default;
    private static readonly Actor Super = new("u-admin", "admin@psi.sample", Admin);
    private static readonly Actor Adm = new("u-admin2", "admin2@psi.sample", Useradmin);
    private static readonly Actor Cx = new("u-cxmgr", "cx.manager@psi.sample", Cxmgr);

    private static SurveyInvitation Inv(int daysAgo, string product, string instrument = "csat_ces", string moment = "call_survey", string kind = "invite", string? ev = null) =>
        new($"i{daysAgo}{product}{kind}", "p1", product, instrument, moment, kind, ev ?? $"e-{daysAgo}-{product}", Now.AddDays(-daysAgo), "whatsapp");
    /// <summary>An event id that lands in the sample for 50 % products (bucket under 50).</summary>
    private static string InSample() => Enumerable.Range(0, 500).Select(i => $"ev-{i}").First(e => ContactPolicyRules.SampleBucket(e) < 50);
    private static SurveyCandidate C(string product, string moment = "tour_end", string instrument = "csat_ces", string? ev = null, string kind = "invite") =>
        new("p1", product, instrument, moment, ev ?? InSample(), Now, kind);

    [Fact]
    public void A_customer_asked_by_three_products_can_still_be_asked_by_a_fourth()
    {
        var h = new[] { Inv(25, "re"), Inv(17, "pm", moment: "maintenance_repair"), Inv(9, "cl", moment: "digital_step") };
        Assert.True(ContactPolicyRules.Decide(P, C("to"), h, Now).Send);
    }

    [Fact]
    public void Global_cap_gap_and_product_cap()
    {
        var four = new[] { Inv(28, "re"), Inv(21, "af"), Inv(14, "cl"), Inv(7, "wl") };
        Assert.Equal(ContactReason.GlobalCap, ContactPolicyRules.Decide(P, C("to"), four, Now).Reason);
        Assert.Equal(ContactReason.MinGap, ContactPolicyRules.Decide(P, C("to"), [Inv(3, "re")], Now).Reason);
        // a second PropX CSAT within 30 days is product_cap; a PropX NPS in the same period is allowed
        var propx = new[] { Inv(20, "pm", moment: "maintenance_repair") };
        Assert.Equal(ContactReason.ProductCap, ContactPolicyRules.Decide(P, C("pm", "amc_visit"), propx, Now).Reason);
        Assert.True(ContactPolicyRules.Decide(P, C("pm", "lease_renewal", "nps"), propx, Now).Send);
    }

    [Fact]
    public void Reminders_and_in_app_ratings_do_not_count_and_the_recovery_resurvey_goes_once_over_every_cap()
    {
        var h = new[] { Inv(28, "re"), Inv(21, "af"), Inv(14, "cl"), Inv(12, "wl", kind: "reminder"), Inv(10, "to", kind: "in_app") };
        Assert.True(ContactPolicyRules.Decide(P, C("ev", "digital_step"), h, Now).Send);
        var full = new[] { Inv(28, "re"), Inv(21, "af"), Inv(14, "cl"), Inv(2, "wl") };
        Assert.True(ContactPolicyRules.Decide(P, C("re", ContactPolicyRules.Recovery, ev: "complaint-9"), full, Now).Send);
        var after = full.Append(Inv(0, "re", moment: ContactPolicyRules.Recovery, ev: "complaint-9")).ToList();
        Assert.Equal(ContactReason.Duplicate, ContactPolicyRules.Decide(P, C("re", ContactPolicyRules.Recovery, ev: "complaint-9"), after, Now).Reason);
    }

    [Fact]
    public void Sampling_is_about_half_at_50_percent_and_the_same_for_a_replayed_event()
    {
        var sent = Enumerable.Range(0, 1000).Count(i => ContactPolicyRules.Decide(P, C("to", ev: $"tour-{i}"), [], Now).Send);
        Assert.True(sent is >= 420 and <= 580, $"sent {sent}");
        for (var i = 0; i < 50; i++)
            Assert.Equal(ContactPolicyRules.Decide(P, C("to", ev: $"tour-{i}"), [], Now), ContactPolicyRules.Decide(P, C("to", ev: $"tour-{i}"), [], Now));
        Assert.True(ContactPolicyRules.IsLate(P, Now.AddHours(-49), Now));
        Assert.False(ContactPolicyRules.IsLate(P, Now.AddHours(-47), Now));
    }

    [Fact]
    public void Brand_nps_has_its_own_cap_and_validation_keeps_the_ranges()
    {
        Assert.Equal(ContactReason.BrandNpsCap, ContactPolicyRules.Decide(P, C("re", ContactPolicyRules.BrandNps, "nps"), [Inv(100, "re", "nps", ContactPolicyRules.BrandNps)], Now).Reason);
        Assert.Empty(ContactPolicyRules.Validate(P));
        Assert.NotEmpty(ContactPolicyRules.Validate(P with { MaxInvites = 0 }));
        Assert.NotEmpty(ContactPolicyRules.Validate(P with { Priorities = P.Priorities.Skip(1).ToList() }));
        Assert.NotEmpty(ContactPolicyRules.Validate(P with { Products = [.. P.Products, new ContactProductRule("xx", 30, 90, 100)] }));
    }

    private sealed record Rig(ContactPolicyService Svc, InMemoryAuditStore Audit, ISurveyContactStore Store, FakeClock Clock);
    private static Rig Make()
    {
        var clock = new FakeClock(Now);
        var audit = new InMemoryAuditStore();
        var settingsStore = new InMemorySettingsStore();
        var settings = new SettingsService(settingsStore, new AuditService(audit, clock), clock, [new ContactPolicyValidator()]);
        var store = new PgSurveyContactStore(new InMemoryDocs());
        return new Rig(new ContactPolicyService(settingsStore, settings, store, clock), audit, store, clock);
    }

    [Fact]
    public async Task Only_the_super_admin_and_the_admin_change_it_each_save_is_a_version_with_an_audited_diff()
    {
        var r = Make();
        Assert.Equal(0, (await r.Svc.GetAsync(Cx)).Value!.Version);   // defaults apply, and the CX side reads them
        Assert.Equal(Failure.Forbidden, (await r.Svc.PutAsync(Cx, P with { MaxInvites = 5 }, 0)).Error);
        Assert.Equal(Failure.Invalid, (await r.Svc.PutAsync(Super, P with { WindowDays = 3 }, 0)).Error);
        var v1 = await r.Svc.PutAsync(Super, P with { MaxInvites = 5 }, 0);
        Assert.Equal(1, v1.Value!.Version);
        Assert.Equal(Failure.Conflict, (await r.Svc.PutAsync(Adm, P, 0)).Error);   // stale
        Assert.True((await r.Svc.PutAsync(Adm, P with { MaxInvites = 5, Products = P.Products.Select(x => x.Product == "to" ? x with { SamplePct = 40 } : x).ToList() }, 1)).IsOk);
        Assert.Equal(2, (await r.Svc.VersionsAsync(Super)).Value!.Count);
        Assert.Equal(Failure.Forbidden, (await r.Svc.VersionsAsync(Cx)).Error);
        var lines = (await r.Audit.QueryAsync(new AuditQuery(Take: 10))).Items.Where(e => e.Kind == AuditKind.ContactPolicyChanged).Select(e => e.Detail.En).ToList();
        Assert.Contains(lines, l => l.Contains("maxInvites: 4 → 5"));
        Assert.Contains(lines, l => l.Contains("to: CSAT/CES 30d, NPS 90d, sample 40%"));
    }

    [Fact]
    public async Task Two_due_together_the_higher_priority_goes_the_other_waits_then_expires_and_every_decision_is_logged()
    {
        var r = Make();
        var repair = new SurveyCandidate("p1", "pm", "csat_ces", "maintenance_repair", "rep-1", Now);
        var amc = new SurveyCandidate("p1", "pm", "csat_ces", "amc_visit", "amc-1", Now);
        var first = await r.Svc.CompeteAsync([(amc, Now), (repair, Now)]);
        Assert.Equal("maintenance_repair", first.Send!.Moment);
        Assert.Single(first.Wait);
        await r.Svc.RecordSentAsync(first.Send, "whatsapp");
        r.Clock.Advance(TimeSpan.FromDays(4));
        var later = await r.Svc.CompeteAsync([(amc, Now)]);
        Assert.Null(later.Send);
        Assert.Equal(ContactReason.QueueExpired, later.Dropped.Single().Reason);
        var log = (await r.Svc.SendLogAsync(Cx, "pm", null, null, null)).Value!;
        Assert.Contains(log, l => l.Sent && l.Moment == "maintenance_repair");
        Assert.Contains(log, l => l.Reason == ContactReason.QueueExpired);
        Assert.Equal(Failure.Forbidden, (await r.Svc.SendLogAsync(new Actor("x", "x@psi.sample", Cxteam), null, null, null, null)).Error);
        // the preview replays the last 30 days with a draft
        var preview = await r.Svc.PreviewAsync(Super, P with { MaxInvites = 1 });
        Assert.True(preview.IsOk);
        Assert.True(preview.Value!.Candidates >= 1);
    }
}
