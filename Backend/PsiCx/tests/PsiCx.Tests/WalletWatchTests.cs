using System.Text.Json;
using PsiCx.Application;
using PsiCx.Domain;
using PsiCx.Infrastructure;
using PsiCx.Infrastructure.Postgres;

namespace PsiCx.Tests;

/// <summary>30 Nov: the waits worked out from the Wallet's events become signals; the relationship NPS comes due 30 days after the wallet is created.</summary>
public class WalletWatchTests
{
    // a Monday morning, so working days are plain
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    private sealed class SpySender : IProductSurveySender
    {
        public readonly List<ProductSurveyRequest> Sent = [];
        public Task<SendOutcome> SendAsync(ProductSurveyRequest r, CancellationToken ct = default) { Sent.Add(r); return Task.FromResult(SendOutcome.NotConfigured); }
    }

    private sealed record Rig(ProductEventService Events, WalletWatchService Watch, InMemorySignalStore Signals, PgProductEventStore Store, SpySender Sender, FakeClock Clock);

    private static async Task<Rig> Make()
    {
        var clock = new FakeClock(Start);
        var cols = new InMemoryCollectionStore();
        await cols.TrySaveAsync(new CollectionDoc("persons", JsonDocument.Parse("""[{"id":"p-7","envId":"auh","environment":"Abu Dhabi","language":"ar"},{"id":"p-8"}]""").RootElement, 1, Start, "seed"), 0);
        var settingsStore = new InMemorySettingsStore();
        var audit = new AuditService(new InMemoryAuditStore(), clock);
        var gate = new ContactPolicyService(settingsStore, new SettingsService(settingsStore, audit, clock), new PgSurveyContactStore(new InMemoryDocs()), clock);
        var store = new PgProductEventStore(new InMemoryDocs());
        var signals = new InMemorySignalStore();
        var sender = new SpySender();
        return new Rig(new ProductEventService(store, gate, new InteractionsTimeline(cols, clock), cols, clock, sender),
            new WalletWatchService(store, signals, gate, cols, audit, clock, sender), signals, store, sender, clock);
    }

    private static ProductEvent Ev(string id, string type, DateTimeOffset at, string contact = "p-7") => new(id, type, at, contact, Platform: "web");

    [Fact]
    public async Task A_wait_past_its_time_becomes_one_signal_and_a_closed_wait_none()
    {
        var r = await Make();
        await r.Events.ReceiveAsync("wl", Ev("e-1", "document_uploaded", Start));
        await r.Events.ReceiveAsync("wl", Ev("e-2", "viewing_requested", Start));
        await r.Events.ReceiveAsync("wl", Ev("e-3", "call_requested", Start, "p-8"));      // no environment on the person's record: waits
        r.Clock.Now = Start.AddDays(1);
        await r.Events.ReceiveAsync("wl", Ev("e-4", "viewing_booked", Start.AddDays(1)));   // closes the viewing wait
        Assert.Equal(0, (await r.Watch.RunAsync()).Signals);                                // nothing is late yet
        r.Clock.Now = Start.AddDays(8);                                                      // more than 5 working days later
        Assert.Equal(1, (await r.Watch.RunAsync()).Signals);
        var s = Assert.Single(await r.Signals.ListAsync());
        Assert.Equal(("wallet_document_pending", ProductId.Wl, EnvId.Auh, "p-7", SignalKind.Breach), (s.Category, s.Product, s.EnvId, s.PersonId, s.Kind));
        Assert.Equal(0, (await r.Watch.RunAsync()).Signals);                                // counted once
    }

    [Fact]
    public async Task The_relationship_NPS_comes_due_on_day_30_once_and_waits_for_a_channel()
    {
        var r = await Make();
        await r.Events.ReceiveAsync("wl", Ev("e-1", "wallet_created", Start));
        r.Clock.Now = Start.AddDays(29);
        Assert.Equal(0, (await r.Watch.RunAsync()).NpsPlanned);
        r.Clock.Now = Start.AddDays(31);
        Assert.Equal(1, (await r.Watch.RunAsync()).NpsPlanned);
        Assert.Equal(0, (await r.Watch.RunAsync()).NpsPlanned);                             // decided once
        var nps = r.Sender.Sent.Single(x => x.Instrument == "nps");
        Assert.Equal(("p-7", WalletWatchService.NpsMoment, "ar"), (nps.ContactId, nps.Moment, nps.Language));
        Assert.Equal("planned", (await r.Store.ListAsync("wl")).Single(x => x.Event.Type == "nps_due").SurveyStatus);
    }
}
