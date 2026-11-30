using System.Text.Json;
using PsiCx.Domain;
using PsiCx.Rules;

namespace PsiCx.Application;

/// <summary>
/// 30 Nov: what the portal works out from the PSI Wallet's events on its own, every hour.
/// 1. Signals when an investor is left waiting (Wallet review, 19 Nov: "problems found early"). Each is counted, not worked, and the
///    usual pattern rules decide whether it becomes a corrective action. The waits [Proposed, the owner confirms the numbers]:
///    setup started and the wallet not created in 7 days; a property added and not verified in 5 working days; a document uploaded and
///    not verified in 5 working days; a call with the advisor requested and not held in 2 working days; a viewing requested and not
///    booked in 2 working days. The wait is closed by the matching event for the same investor after it.
/// 2. The relationship NPS 30 days after the wallet was created, then once a year (decided 30 Nov), through the contact policy like every
///    survey. Until a sending channel is connected it stays "planned".
/// A signal needs the investor's environment (from the event or the person's record); without one it waits for the record.
/// </summary>
public sealed class WalletWatchService(IProductEventStore events, ISignalStore signals, IContactGate gate, ICollectionStore collections, AuditService audit, IClock clock,
    IProductSurveySender? sender = null)
{
    public const string Product = "wl";
    public const string NpsMoment = "relationship_nps";

    /// <summary>One wait: the event that opens it, the one that closes it, how long, and the signal's category.</summary>
    public sealed record Wait(string Opens, string Closes, int Days, bool WorkingDays, string Category, Bi Label);

    public static readonly IReadOnlyList<Wait> Waits =
    [
        new("onboarding_started", "wallet_created", 7, false, "wallet_setup_not_finished", new("Wallet: setup started, wallet not created", "المحفظة: بدأ الإعداد ولم تُنشأ المحفظة")),
        new("property_added", "property_verified", 5, true, "wallet_property_pending", new("Wallet: property waiting for verification", "المحفظة: عقار بانتظار التوثيق")),
        new("document_uploaded", "document_verified", 5, true, "wallet_document_pending", new("Wallet: document waiting for verification", "المحفظة: مستند بانتظار التوثيق")),
        new("call_requested", "advisor_call_completed", 2, true, "wallet_call_not_actioned", new("Wallet: call with the advisor not held", "المحفظة: لم تُعقد المكالمة مع المستشار")),
        new("viewing_requested", "viewing_booked", 2, true, "wallet_viewing_no_slot", new("Wallet: viewing requested, no slot booked", "المحفظة: طُلبت معاينة ولم يُحجز موعد")),
    ];

    public sealed record RunResult(int Signals, int NpsPlanned);

    public async Task<RunResult> RunAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var all = await events.ListAsync(Product, ct);
        var people = await PeopleAsync(ct);
        var byContact = all.Where(e => !string.IsNullOrWhiteSpace(e.Event.ContactId)).GroupBy(e => e.Event.ContactId!).ToDictionary(g => g.Key, g => g.ToList());
        var added = 0;
        foreach (var (contact, list) in byContact)
        {
            foreach (var w in Waits)
                foreach (var open in list.Where(e => e.Event.Type == w.Opens))
                {
                    var at = open.Event.OccurredAt;
                    var due = w.WorkingDays ? new DateTimeOffset(WorkingDays.AddWorkingDays(at.UtcDateTime, w.Days), TimeSpan.Zero) : at.AddDays(w.Days);
                    if (now < due) continue;
                    if (list.Any(e => e.Event.Type == w.Closes && e.Event.OccurredAt >= at)) continue;
                    var env = open.Event.EnvId ?? (people.TryGetValue(contact, out var p) ? p.Env : null);
                    if (env is not { } envId) continue;
                    var s = new Signal($"sg-wl-{w.Category}-{open.Event.EventId}", SignalKind.Breach, ProductId.Wl, EnvLabel(envId), envId, w.Category, due, false, contact, null, [open.Event.EventId]);
                    if (await signals.AddAsync(s, ct))
                    {
                        added++;
                        await audit.RecordSystemAsync("PSI Wallet", AuditKind.Action, new Bi($"{w.Label.En} ({open.Event.EventId})", $"{w.Label.Ar} ({open.Event.EventId})"), "/actions/signals", ct);
                    }
                }
        }
        return new RunResult(added, await PlanNpsAsync(all, people, now, ct));
    }

    /// <summary>The relationship NPS on day 30 after the wallet was created, then every 365 days. Each due date is decided once (its own record).</summary>
    private async Task<int> PlanNpsAsync(IReadOnlyList<StoredProductEvent> all, IReadOnlyDictionary<string, (EnvId? Env, string? Language)> people, DateTimeOffset now, CancellationToken ct)
    {
        var planned = 0;
        foreach (var created in all.Where(e => e.Event.Type == "wallet_created" && !string.IsNullOrWhiteSpace(e.Event.ContactId)))
        {
            var start = created.Event.OccurredAt.AddDays(30);
            if (now < start) continue;
            // the latest due date that has come: day 30, then each year after
            var k = (int)Math.Floor((now - start).TotalDays / 365);
            var dueAt = start.AddDays(365 * k);
            var id = $"nps-{k}-{created.Event.EventId}";
            var contact = created.Event.ContactId!.Trim();
            var record = new StoredProductEvent(Product, new ProductEvent(id, "nps_due", dueAt, contact, created.Event.Language), now, NpsMoment);
            if (!await events.TryAddAsync(record, ct)) continue; // already decided
            if (!people.TryGetValue(contact, out var person))
            {
                await events.SaveAsync(record with { SurveyStatus = "skipped:not_in_crm" }, ct);
                continue;
            }
            // the moment is now (the due date), so the late-event rule does not refuse it
            var candidate = new SurveyCandidate(contact, Product, ContactPolicyRules.Nps, NpsMoment, id, now);
            var decision = await gate.CheckAsync(candidate, ct);
            if (!decision.Send)
            {
                await events.SaveAsync(record with { SurveyStatus = $"skipped:{JsonNamingPolicy.SnakeCaseLower.ConvertName(decision.Reason.ToString())}" }, ct);
                continue;
            }
            var outcome = await (sender ?? new NoProductSurveySender()).SendAsync(new ProductSurveyRequest(Product, contact, NpsMoment, ContactPolicyRules.Nps, "nps", created.Event.Language ?? person.Language, id), ct);
            if (outcome == SendOutcome.Sent) await gate.RecordSentAsync(candidate, null, ct);
            await events.SaveAsync(record with { SurveyStatus = outcome == SendOutcome.Sent ? "sent" : "planned" }, ct);
            planned++;
        }
        return planned;
    }

    private async Task<IReadOnlyDictionary<string, (EnvId? Env, string? Language)>> PeopleAsync(CancellationToken ct)
    {
        var map = new Dictionary<string, (EnvId?, string?)>();
        var persons = await collections.GetAsync("persons", ct);
        if (persons?.Value is not { ValueKind: JsonValueKind.Array } list) return map;
        static string? S(JsonElement o, string n) => o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        foreach (var p in list.EnumerateArray())
        {
            if (p.ValueKind != JsonValueKind.Object || S(p, "id") is not { } id) continue;
            EnvId? env = S(p, "envId") is { } e && Enum.TryParse<EnvId>(e, true, out var x) ? x : null;
            map[id] = (env, S(p, "language"));
        }
        return map;
    }

    private static string EnvLabel(EnvId e) => e switch { EnvId.Dub => "Dubai", EnvId.Auh => "Abu Dhabi", EnvId.Ast => "PSI Assets", _ => "PSI-AI" };
}
