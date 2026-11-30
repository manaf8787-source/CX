using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Infrastructure.Postgres;

namespace PsiCx.Tests;

/// <summary>30 Nov: product apps (PSI Wallet first) send events; the portal puts them on the timeline, decides on a survey and sends it.</summary>
public class ProductEventTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    private sealed class SpySender(SendOutcome outcome) : IProductSurveySender
    {
        public readonly List<ProductSurveyRequest> Sent = [];
        public Task<SendOutcome> SendAsync(ProductSurveyRequest r, CancellationToken ct = default) { Sent.Add(r); return Task.FromResult(outcome); }
    }

    private static async Task<(ProductEventService Svc, PgProductEventStore Store, InMemoryCollectionStore Cols, SpySender Sender, FakeClock Clock)> Make(SendOutcome outcome = SendOutcome.Sent)
    {
        var clock = new FakeClock(Now);
        var cols = new InMemoryCollectionStore();
        await cols.TrySaveAsync(new CollectionDoc("persons", JsonDocument.Parse("""[{"id":"p-7","envId":"auh","environment":"Abu Dhabi","language":"ar"}]""").RootElement, 1, Now, "seed"), 0);
        var settingsStore = new InMemorySettingsStore();
        var audit = new AuditService(new InMemoryAuditStore(), clock);
        var gate = new ContactPolicyService(settingsStore, new SettingsService(settingsStore, audit, clock), new PgSurveyContactStore(new InMemoryDocs()), clock);
        var store = new PgProductEventStore(new InMemoryDocs());
        var sender = new SpySender(outcome);
        return (new ProductEventService(store, gate, new InteractionsTimeline(cols, clock), cols, clock, sender), store, cols, sender, clock);
    }

    private static ProductEvent Ev(string id, string type, string? contact = "p-7") => new(id, type, Now.AddMinutes(-1), contact, Platform: "web");

    [Fact]
    public async Task A_wallet_touchpoint_goes_on_the_timeline_and_the_portal_sends_the_survey_once()
    {
        var (svc, store, cols, sender, _) = await Make();
        var r = await svc.ReceiveAsync("wl", Ev("e-1", "wallet_created"));
        Assert.False(r.Value!.Duplicate);
        var sent = sender.Sent.Single();
        Assert.Equal(("p-7", "digital_step", "setup", "ar"), (sent.ContactId, sent.Moment, sent.QuestionSet, sent.Language)); // the person's language from the CRM copy
        Assert.Equal("sent", (await store.ListAsync("wl")).Single().SurveyStatus);

        var line = (await cols.GetAsync("interactions"))!.Value.EnumerateArray().Single();
        Assert.Equal(("p-7", "wallet", "auh", "Wallet: wallet created"), (line.GetProperty("personKey").GetString(), line.GetProperty("channel").GetString(),
            line.GetProperty("envId").GetString(), line.GetProperty("reason").GetString()));

        Assert.True((await svc.ReceiveAsync("wl", Ev("e-1", "wallet_created"))).Value!.Duplicate); // the outbox resends: nothing twice
        Assert.Single(sender.Sent);
        Assert.Single((await cols.GetAsync("interactions"))!.Value.EnumerateArray());

        await svc.ReceiveAsync("wl", Ev("e-2", "property_added"));                                // a second survey the same day: the 7-day gap
        Assert.Single(sender.Sent);
        Assert.Equal("skipped:min_gap", (await store.ListAsync("wl")).Single(x => x.Event.EventId == "e-2").SurveyStatus);
    }

    [Fact]
    public async Task Signal_moments_open_no_survey_and_nobody_outside_the_crm_is_surveyed()
    {
        var (svc, store, _, sender, _) = await Make();
        await svc.ReceiveAsync("wl", Ev("e-3", "upload_failed") with { Data = JsonDocument.Parse("""{"reason":"File too large"}""").RootElement });
        await svc.ReceiveAsync("wl", Ev("e-4", "advisor_call_completed", "p-unknown"));
        await svc.ReceiveAsync("wl", Ev("e-5", "property_added", null));
        Assert.Empty(sender.Sent);
        var all = await store.ListAsync("wl");
        Assert.Null(all.Single(x => x.Event.EventId == "e-3").SurveyStatus);
        Assert.Equal("skipped:not_in_crm", all.Single(x => x.Event.EventId == "e-4").SurveyStatus);
        Assert.Equal("skipped:no_contact", all.Single(x => x.Event.EventId == "e-5").SurveyStatus);
    }

    [Fact]
    public async Task Until_a_channel_is_connected_the_survey_stays_planned_and_is_not_counted()
    {
        var (svc, store, _, _, _) = await Make(SendOutcome.NotConfigured);
        await svc.ReceiveAsync("wl", Ev("e-6", "advisor_call_completed"));
        await svc.ReceiveAsync("wl", Ev("e-7", "property_added"));
        Assert.All(await store.ListAsync("wl"), x => Assert.Equal("planned", x.SurveyStatus)); // nothing counted, so the second is not capped
    }

    [Fact]
    public async Task Bad_events_are_refused_with_the_reason()
    {
        var (svc, _, _, _, clock) = await Make();
        Assert.Equal(Failure.NotFound, (await svc.ReceiveAsync("to", Ev("e-8", "tour_ended"))).Error);       // Tour Estate does not send events yet
        var unknown = await svc.ReceiveAsync("wl", Ev("e-9", "uplod_failed"));
        Assert.Equal(Failure.Invalid, unknown.Error);
        Assert.Contains("upload_failed", unknown.Message);                                                 // the known types are listed
        Assert.Equal(Failure.Invalid, (await svc.ReceiveAsync("wl", Ev("", "app_opened"))).Error);
        Assert.Equal(Failure.Invalid, (await svc.ReceiveAsync("wl", Ev("e-10", "app_opened") with { OccurredAt = clock.UtcNow.AddHours(1) })).Error);
        Assert.Equal(Failure.Invalid, (await svc.ReceiveAsync("wl", Ev("e-11", "app_opened") with { Language = "fr" })).Error);
        Assert.Equal(Failure.Invalid, (await svc.ReceiveAsync("wl", Ev("e-12", "app_opened") with { Platform = "windows" })).Error);
    }
}
