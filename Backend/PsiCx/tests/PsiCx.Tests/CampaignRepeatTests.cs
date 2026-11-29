using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Rules;
using static PsiCx.Domain.RoleId;

namespace PsiCx.Tests;

public class CampaignRepeatTests
{
    private static readonly Actor Cx = new("u-cx", "cx@psi.sample", Cxmgr);
    private static readonly Actor Team = new("u-t", "t@psi.sample", Cxteam);
    private static readonly Actor Mkt = new("u-m", "m@psi.sample", Marketing);
    private static readonly Actor Exec1 = new("u-exec", "exec@psi.sample", Exec);
    private static readonly DateOnly Today = new(2026, 11, 26);

    private sealed record Rig(AiCallService Calls, MarketingAiCampaignService Mkt, CampaignLinkService Links, ContactRepeatService Repeats, InMemoryContactProfiles Profiles, FakeClock Clock, ISettingsStore Settings);

    private static Rig Make()
    {
        var clock = new FakeClock(DateTimeOffset.Parse("2026-11-26T08:00:00Z")); // 12:00 Gulf
        var dir = new InMemoryCallContactDirectory();
        var settings = new InMemorySettingsStore();
        var answers = new InMemorySurveyResponseStore();
        var surveys = new CallSurveyService(new InMemoryCallSurveyStore(), dir, new FakeSender(), new SettingsCallSurveyRuleSource(settings), new DefaultRules(), answers, new SurveyService(answers, clock), clock);
        var signals = new SignalService(new InMemorySignalStore(), new SettingsFixClockInputs(settings, new NoVipPatterns()), clock);
        var linkSource = new SettingsCampaignLinkSource(settings);
        var store = new InMemoryAiCallStore();
        var calls = new AiCallService(store, new SettingsBrightcallMappingSource(settings), new SettingsCallSurveyRuleSource(settings), surveys, signals, dir, clock, linkSource);
        var touches = new InMemoryContactTouchStore();
        var profiles = new InMemoryContactProfiles();
        return new Rig(calls, new MarketingAiCampaignService(store, touches, linkSource, new SettingsMarketingAiConfigSource(settings), calls, clock), new CampaignLinkService(store, touches, linkSource, calls, clock), new ContactRepeatService(touches, profiles, linkSource, clock), profiles, clock, settings);
    }

    private static AiCallDailyRow Row(DateOnly d, string campaign, string outcome, int calls, decimal cost = 1m) => new(d, EnvId.Auh, campaign, outcome, calls, calls, cost);
    private static async Task Sync(Rig r, params AiCallDailyRow[] rows) =>
        Assert.True((await r.Calls.SyncDailyAsync(Cx, new AiCallSync(Today.AddDays(-10), Today, rows, []))).IsOk);

    private static async Task SetLinks(Rig r, Dictionary<string, CampaignLink> links)
    {
        var json = JsonSerializer.SerializeToElement(links, PsiJson.Create());
        Assert.Null(new CampaignLinksValidator().Validate(json, null));
        await r.Settings.TryAppendAsync(new SettingVersion(SettingKeys.CampaignLinks, 1, json, r.Clock.Now, "u-cx", Cxmgr, null));
    }

    private static TouchIn T(string? crm, string campaign, TouchChannel ch, DateOnly day, string status = "delivered", int hour = 6, string? ext = null)
        => new(crm, EnvId.Auh, new DateTimeOffset(day.ToDateTime(new TimeOnly(hour, 0)), TimeSpan.Zero), campaign, ch, ch == TouchChannel.AiCall ? "answered" : status, ch == TouchChannel.AiCall ? 30 : null, ext);

    [Fact]
    public async Task A_from_to_range_counts_only_the_days_inside_it_and_both_ends_are_included()
    {
        var r = Make();
        await Sync(r, Row(Today.AddDays(-6), "A", "No Answer", 1), Row(Today.AddDays(-2), "A", "No Answer", 10), Row(Today.AddDays(-1), "A", "No Answer", 100), Row(Today, "A", "No Answer", 1000));
        Assert.Equal(110, (await r.Calls.SummaryAsync(Cx, 30, null, null, Today.AddDays(-2), Today.AddDays(-1))).Value!.Calls);
        Assert.Equal(1110, (await r.Calls.SummaryAsync(Cx, 30, null, null, Today.AddDays(-2))).Value!.Calls);
        Assert.Equal(1000, (await r.Calls.SummaryAsync(Cx, 30, null, null, Today, Today)).Value!.Calls);
        Assert.Equal(Failure.Invalid, (await r.Calls.SummaryAsync(Cx, 30, null, null, Today, Today.AddDays(-1))).Error);
        Assert.Equal(Failure.Invalid, (await r.Calls.SummaryAsync(Cx, 30, null, null, Today.AddDays(-800), Today)).Error);
        Assert.True((await r.Calls.SummaryAsync(Cx, 30, null, null, Today.AddDays(-700), Today)).IsOk);
    }

    [Fact]
    public async Task Customer_campaigns_are_the_default_and_each_type_or_all_can_be_chosen()
    {
        var r = Make();
        await Sync(r, Row(Today, "MKT-2026-031 Lagoons", "No Answer", 10), Row(Today, "CX Interview Nov", "No Answer", 20), Row(Today, "Hiring", "No Answer", 40), Row(Today, "Dialler test", "No Answer", 80));
        await SetLinks(r, new()
        {
            ["CX Interview Nov"] = new(CampaignKind.CxInterview, "cl-1"),
            ["Hiring"] = new(CampaignKind.Hr, null),
            ["Dialler test"] = new(CampaignKind.Test, null),
        });
        Assert.Equal(30, (await r.Calls.SummaryAsync(Cx, 7, null, null)).Value!.Calls);
        Assert.Equal(10, (await r.Calls.SummaryAsync(Cx, 7, null, null, null, null, [CampaignKind.Marketing])).Value!.Calls);
        Assert.Equal(40, (await r.Calls.SummaryAsync(Cx, 7, null, null, null, null, [CampaignKind.Hr])).Value!.Calls);
        Assert.Equal(150, (await r.Calls.SummaryAsync(Cx, 7, null, null, null, null, Enum.GetValues<CampaignKind>())).Value!.Calls);
    }

    [Fact]
    public async Task A_code_in_the_name_links_the_campaign_a_new_one_is_marketing_and_unlinked_customer_campaigns_are_warned()
    {
        var r = Make();
        await Sync(r, Row(Today, "MKT-2026-031 Lagoons", "No Answer", 1), Row(Today, "Something new", "No Answer", 1), Row(Today, "CX Interview Nov", "No Answer", 1), Row(Today, "Hiring", "No Answer", 1));
        await SetLinks(r, new() { ["CX Interview Nov"] = new(CampaignKind.CxInterview, "cl-1"), ["Hiring"] = new(CampaignKind.Hr, null) });
        var l = (await r.Links.LinksAsync(Cx)).Value!;
        var auto = l.Campaigns.Single(c => c.Campaign.StartsWith("MKT"));
        Assert.Equal("MKT-2026-031", auto.LinkedTo);
        Assert.True(auto.Auto);
        var fresh = l.Campaigns.Single(c => c.Campaign == "Something new");
        Assert.Equal(CampaignKind.Marketing, fresh.Kind);
        Assert.Null(fresh.LinkedTo);
        Assert.True(fresh.NeedsLink);
        Assert.True(l.Campaigns.Single(c => c.Campaign == "CX Interview Nov").Edited);
        Assert.False(l.Campaigns.Single(c => c.Campaign == "Hiring").NeedsLink);
        Assert.Equal(1, l.Unlinked);
        Assert.Equal(Failure.Forbidden, (await r.Links.LinksAsync(Mkt)).Error);
    }

    [Fact]
    public void The_links_setting_is_validated_and_only_the_cx_manager_edits_it()
    {
        var v = new CampaignLinksValidator();
        string? Check(object o) => v.Validate(JsonSerializer.SerializeToElement(o, PsiJson.Create()), null);
        Assert.Null(Check(new Dictionary<string, CampaignLink> { ["a"] = new(CampaignKind.Marketing, "MKT-2026-001") }));
        Assert.NotNull(Check(new Dictionary<string, CampaignLink> { ["a"] = new(CampaignKind.Marketing, "campaign 1") }));
        Assert.NotNull(Check(new Dictionary<string, CampaignLink> { ["a"] = new(CampaignKind.Hr, "x") }));
        Assert.NotNull(Check(new Dictionary<string, CampaignLink> { ["a"] = new(CampaignKind.CxInterview, " ") }));
        Assert.NotNull(Check(new[] { 1, 2 }));
        Assert.True(SettingKeys.CanEdit(SettingKeys.CampaignLinks, Cxmgr));
        Assert.False(SettingKeys.CanEdit(SettingKeys.CampaignLinks, Cxteam));
    }

    [Fact]
    public async Task Linked_numbers_read_through_the_link_and_the_cost_per_lead_counts_the_ai()
    {
        var r = Make();
        await Sync(r, Row(Today, "MKT-2026-031 Lagoons", "Interested", 10, 2m), Row(Today, "MKT-2026-031 Lagoons", "No Answer", 30, 3m), Row(Today, "Other", "Interested", 99, 50m));
        var n = (await r.Links.LinkedAsync(Mkt, "MKT-2026-031", 7, null, null, 1000m, 10)).Value!;
        var s = (await r.Calls.SummaryAsync(Cx, 7, null, "MKT-2026-031 Lagoons")).Value!;
        Assert.Equal(40, n.Calls);
        Assert.Equal(s.Cost, n.AiCost);
        Assert.Equal(s.Leads, n.Leads);
        Assert.Equal(Math.Round((1000m + s.Cost) / (10 + s.Leads), 2), n.CostPerLeadWithAi);
        Assert.Equal("MKT-2026-031 Lagoons", string.Join(",", n.Campaigns));
        Assert.Null((await r.Links.LinkedAsync(Mkt, "MKT-2026-031", 7, null, null, null, 10)).Value!.CostPerLeadWithAi);
        Assert.Null((await r.Links.LinkedAsync(Mkt, "MKT-2026-031", 7, null, null, 1000m, 0)).Value!.CostPerLeadWithAi);
        Assert.Equal(0, (await r.Links.LinkedAsync(Exec1, "MKT-2099-001", 7, null, null, null, null)).Value!.Calls);
        Assert.Equal(Failure.Forbidden, (await r.Links.LinkedAsync(new Actor("u-a", "a@psi.sample", Aslead), "MKT-2026-031", 7, null, null, null, null)).Error);
    }

    [Fact]
    public async Task Repeats_count_per_customer_channel_and_campaign_in_one_campaign_and_across()
    {
        var r = Make();
        var d = Today.AddDays(-1);
        var batch = new List<TouchIn>
        {
            T("c1", "MKT-2026-031 A", TouchChannel.AiCall, d, hour: 5), T("c1", "MKT-2026-031 A", TouchChannel.AiCall, d, hour: 7), T("c1", "MKT-2026-031 A", TouchChannel.Whatsapp, d, "read"),
            T("c1", "MKT-2026-040 B", TouchChannel.Sms, d), T("c1", "MKT-2026-041 C", TouchChannel.Email, d),
            T("c2", "MKT-2026-031 A", TouchChannel.AiCall, d), T("c2", "MKT-2026-040 B", TouchChannel.AiCall, d),
            T("c3", "MKT-2026-031 A", TouchChannel.AiCall, d),
            T(null, "MKT-2026-031 A", TouchChannel.AiCall, d), // a number that is not in the CRM: counted, not listed by person
        };
        var ing = (await r.Repeats.IngestAsync(Cx, batch)).Value!;
        Assert.Equal(9, ing.Added);
        var s = (await r.Repeats.SummaryAsync(Cx, 30, null, null, null, null, null)).Value!;
        Assert.Equal(3, s.Customers);
        Assert.Equal(1, s.RepeatedInOne);   // only c1 was contacted more than once inside one campaign
        Assert.Equal(2, s.MultiCampaign);   // c1 (3 campaigns) and c2 (2)
        Assert.Equal(1, s.ThreePlus);       // c1
        Assert.Equal(5, s.MostTouches);
        Assert.Equal(9, s.Attempts);
        Assert.Equal(1, s.UnlistedAttempts);
        var page = (await r.Repeats.ListAsync(Cx, 30, null, null, null, null, null, 2, 1, 20)).Value!;
        Assert.Equal("c1,c2", string.Join(",", page.Rows.Select(x => x.CrmContactId)));
        var c1 = page.Rows[0];
        Assert.Equal(5, c1.Total);
        Assert.Equal(2, c1.Calls);
        Assert.Equal(2, c1.ByChannel.AiCall);
        Assert.Equal(1, c1.ByChannel.Whatsapp);
        Assert.Equal(1, c1.ByChannel.Sms);
        Assert.Equal(1, c1.ByChannel.Email);
        Assert.Equal(3, c1.MaxInOne);
        Assert.Equal(3, c1.PerCampaign.Count);
        var all = (await r.Repeats.ListAsync(Cx, 30, null, null, null, null, null, 1, 1, 20)).Value!;
        Assert.Equal(3, all.Total);
        Assert.Single((await r.Repeats.ListAsync(Cx, 30, null, null, null, null, null, 1, 3, 1)).Value!.Rows);
    }

    [Fact]
    public async Task The_date_range_the_campaign_set_and_the_environment_are_respected()
    {
        var r = Make();
        var old = Today.AddDays(-20);
        await r.Repeats.IngestAsync(Cx, [
            T("c1", "MKT-2026-031 A", TouchChannel.AiCall, old), T("c1", "MKT-2026-031 A", TouchChannel.AiCall, Today.AddDays(-1)),
            T("c1", "Hiring", TouchChannel.AiCall, Today.AddDays(-1)),
            T("c2", "MKT-2026-031 A", TouchChannel.Sms, Today.AddDays(-1)), T("c2", "MKT-2026-031 A", TouchChannel.Sms, Today.AddDays(-1), hour: 8),
        ]);
        await SetLinks(r, new() { ["Hiring"] = new(CampaignKind.Hr, null) });
        // last 30 days, customer campaigns: c1 has two marketing attempts (the HR one is not counted), c2 has two
        Assert.Equal(2, (await r.Repeats.ListAsync(Cx, 30, null, null, null, null, null, 2, 1, 20)).Value!.Total);
        // last 7 days: c1 has one counted attempt left
        Assert.Equal("c2", string.Join(",", (await r.Repeats.ListAsync(Cx, 7, null, null, null, null, null, 2, 1, 20)).Value!.Rows.Select(x => x.CrmContactId)));
        // explicit range that holds only the old day
        Assert.Equal(1, (await r.Repeats.SummaryAsync(Cx, null, old, old, null, null, null)).Value!.Customers);
        // HR included: c1 now has three
        Assert.Equal(3, (await r.Repeats.ListAsync(Cx, 30, null, null, null, Enum.GetValues<CampaignKind>(), null, 2, 1, 20)).Value!.Rows.Single(x => x.CrmContactId == "c1").Total);
        // one campaign alone
        Assert.Equal(0, (await r.Repeats.SummaryAsync(Cx, 30, null, null, null, null, "Hiring")).Value!.RepeatedInOne);
        // another environment sees nothing
        Assert.Equal(0, (await r.Repeats.SummaryAsync(Cx, 30, null, null, EnvId.Dub, null, null)).Value!.Customers);
        Assert.Equal(Failure.Invalid, (await r.Repeats.SummaryAsync(Cx, null, Today, Today.AddDays(-1), null, null, null)).Error);
    }

    [Fact]
    public async Task The_day_is_the_gulf_day_so_an_evening_attempt_belongs_to_the_next_calendar_day()
    {
        var r = Make();
        var d = Today.AddDays(-1);
        // 21:30 UTC on the 25th is 01:30 on the 26th in the Gulf
        await r.Repeats.IngestAsync(Cx, [T("c1", "MKT-2026-031 A", TouchChannel.AiCall, d, hour: 21), T("c1", "MKT-2026-031 A", TouchChannel.AiCall, d, hour: 22)]);
        Assert.Equal(0, (await r.Repeats.SummaryAsync(Cx, null, d, d, null, null, null)).Value!.Customers);
        Assert.Equal(1, (await r.Repeats.SummaryAsync(Cx, null, Today, Today, null, null, null)).Value!.Customers);
    }

    [Fact]
    public async Task Detail_lists_every_attempt_newest_first_and_names_follow_the_customer_name_rule()
    {
        var r = Make();
        var d = Today.AddDays(-1);
        r.Profiles.Set("c1", new ContactProfile("Sample Customer", "Investor"));
        await r.Repeats.IngestAsync(Cx, [T("c1", "MKT-2026-031 A", TouchChannel.AiCall, d, hour: 5), T("c1", "MKT-2026-031 A", TouchChannel.Whatsapp, d, "read", 9)]);
        var page = (await r.Repeats.ListAsync(Cx, 30, null, null, null, null, null, 1, 1, 20)).Value!;
        Assert.Equal("Sample Customer", page.Rows[0].Name);
        Assert.Equal("Investor", page.Rows[0].Persona);
        var det = (await r.Repeats.DetailAsync(Team, "c1", 30, null, null, null)).Value!;
        Assert.Equal(2, det.Total);
        Assert.Equal(TouchChannel.Whatsapp, det.Attempts[0].Channel);
        Assert.Equal(TouchChannel.AiCall, det.Attempts[1].Channel);
        Assert.Equal(30, det.Attempts[1].DurationSec);
        Assert.Equal(Failure.NotFound, (await r.Repeats.DetailAsync(Cx, "nobody", 30, null, null, null)).Error);
        // a role without names would see the CRM id only; Exec may see names but may not open this page at all
        Assert.Equal(Failure.Forbidden, (await r.Repeats.ListAsync(Exec1, 30, null, null, null, null, null, 1, 1, 20)).Error);
        Assert.Equal(Failure.Forbidden, (await r.Repeats.DetailAsync(Mkt, "c1", 30, null, null, null)).Error);
    }

    [Fact]
    public async Task Ingest_dedupes_by_id_or_by_contact_time_campaign_channel_and_refuses_bad_lines()
    {
        var r = Make();
        var d = Today.AddDays(-1);
        var a = (await r.Repeats.IngestAsync(Cx, [T("c1", "A", TouchChannel.AiCall, d, ext: "call-1"), T("c1", "A", TouchChannel.AiCall, d, ext: "call-1"), T("c2", "A", TouchChannel.Sms, d), T("c2", "A", TouchChannel.Sms, d)])).Value!;
        Assert.Equal(4, a.Received);
        Assert.Equal(2, a.Added);
        Assert.Equal(0, (await r.Repeats.IngestAsync(Cx, [T("c1", "A", TouchChannel.AiCall, d, ext: "call-1")])).Value!.Added);
        var future = new TouchIn("c1", EnvId.Auh, r.Clock.UtcNow.AddHours(2), "A", TouchChannel.Sms, "delivered");
        Assert.Equal(Failure.Invalid, (await r.Repeats.IngestAsync(Cx, [future])).Error);
        Assert.Equal(Failure.Invalid, (await r.Repeats.IngestAsync(Cx, [new TouchIn("c1", EnvId.Auh, r.Clock.UtcNow.AddDays(-1), "A", TouchChannel.Sms, "answered")])).Error);
        Assert.Equal(Failure.Invalid, (await r.Repeats.IngestAsync(Cx, [new TouchIn("c1", EnvId.Auh, r.Clock.UtcNow.AddDays(-1), "A", TouchChannel.Email, "delivered", 20)])).Error);
        Assert.Equal(Failure.Invalid, (await r.Repeats.IngestAsync(Cx, [new TouchIn("c1", EnvId.Auh, r.Clock.UtcNow.AddDays(-1), " ", TouchChannel.Sms, "delivered")])).Error);
        Assert.Equal(Failure.Forbidden, (await r.Repeats.IngestAsync(Mkt, [T("c1", "A", TouchChannel.Sms, d)])).Error);
        Assert.Equal(Failure.Unauthenticated, (await r.Repeats.IngestAsync(null, [])).Error);
    }

    [Fact]
    public async Task Ai_campaigns_show_in_the_marketing_menu_by_name_with_their_readings()
    {
        var r = Make();
        await Sync(r, Row(Today, "MKT-2026-031 Lagoons", "Interested", 5, 50m), Row(Today, "MKT-2026-031 Lagoons", "No Answer", 15), Row(Today, "Missoni - AI Sarah", "No Answer", 10), Row(Today, "Hiring", "No Answer", 40));
        await SetLinks(r, new() { ["Hiring"] = new(CampaignKind.Hr, null) });
        var l = (await r.Mkt.ListAsync(Mkt, 7, null, null)).Value!;
        Assert.True(l.Shown);
        Assert.Equal("MKT-2026-031 Lagoons|Missoni - AI Sarah", string.Join("|", l.Campaigns.Select(x => x.Name)));
        var lag = l.Campaigns.Single(x => x.Name.StartsWith("MKT"));
        Assert.Equal("MKT-2026-031", lag.MarketingCode);
        Assert.Equal(20, lag.Calls);
        Assert.Equal(5, lag.Leads);
        Assert.Equal(1, l.Unlinked);
        Assert.Null(l.Campaigns.Single(x => x.Name.StartsWith("Missoni")).MarketingCode);
    }

    [Fact]
    public async Task The_marketing_menu_setting_can_hide_the_ai_campaigns_or_the_unlinked_ones_and_only_the_cx_manager_edits_it()
    {
        var r = Make();
        await Sync(r, Row(Today, "MKT-2026-031 Lagoons", "No Answer", 20), Row(Today, "Missoni - AI Sarah", "No Answer", 10));
        async Task Set(string json)
        {
            var el = JsonSerializer.Deserialize<JsonElement>(json);
            Assert.Null(new MarketingAiConfigValidator().Validate(el, null));
            var ver = ((await r.Settings.CurrentAsync(SettingKeys.MarketingAiCampaigns))?.Version ?? 0) + 1;
            await r.Settings.TryAppendAsync(new SettingVersion(SettingKeys.MarketingAiCampaigns, ver, el, r.Clock.Now, "u-cx", Cxmgr, null));
        }
        await Set("{\"includeUnlinked\":false}");
        Assert.Equal("MKT-2026-031 Lagoons", string.Join("|", (await r.Mkt.ListAsync(Cx, 7, null, null)).Value!.Campaigns.Select(x => x.Name)));
        await Set("{\"show\":false}");
        var hidden = (await r.Mkt.ListAsync(Cx, 7, null, null)).Value!;
        Assert.False(hidden.Shown);
        Assert.Empty(hidden.Campaigns);
        Assert.NotNull(new MarketingAiConfigValidator().Validate(JsonSerializer.Deserialize<JsonElement>("{\"show\":\"yes\"}"), null));
        Assert.True(SettingKeys.CanEdit(SettingKeys.MarketingAiCampaigns, Cxmgr));
        Assert.False(SettingKeys.CanEdit(SettingKeys.MarketingAiCampaigns, Marketing));
    }

    [Fact]
    public async Task The_marketing_menu_is_closed_to_roles_with_no_campaign_page()
    {
        var r = Make();
        Assert.Equal(Failure.Forbidden, (await r.Mkt.ListAsync(new Actor("u-a", "a@psi.sample", Aslead), 7, null, null)).Error);
        Assert.Equal(Failure.Unauthenticated, (await r.Mkt.ListAsync(null, 7, null, null)).Error);
    }
}
