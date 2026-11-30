using System.Text.Json;
using System.Text.Json.Nodes;
using PsiCx.Domain;
using PsiCx.Rules;

namespace PsiCx.Application;

/// <summary>
/// 30 Nov: one event sent by a product app (PSI Wallet first; Club and Tour Estate later), same shape for every product. The app writes it
/// to its own outbox and resends it with the same EventId until the portal confirms (Survey-Contact-Policy-Backend-Spec.md part A, 8).
/// ContactId is the person's CRM contact id (one person across products). Language "en" or "ar". Platform "web", "ios" or "android".
/// EnvId when the app knows the environment; otherwise the person's record decides. Data: free extra fields (the failure reason...).
/// </summary>
public sealed record ProductEvent(
    string EventId, string Type, DateTimeOffset OccurredAt, string? ContactId, string? Language = null, string? Platform = null,
    string? AppVersion = null, EnvId? EnvId = null, JsonElement? Data = null);

/// <summary>The portal's answer to an event: received, or a replay already received. The app is told nothing else: the portal decides on surveys.</summary>
public sealed record ProductEventResult(bool Duplicate);

/// <summary>
/// A stored event: the product, the event as sent, when the portal received it, and what the portal decided about a survey for it:
/// null (the event opens no survey), "planned" (allowed, waiting for a sending channel), "sent", or "skipped:&lt;reason&gt;" (the contact
/// policy's reason, or no_contact).
/// </summary>
public sealed record StoredProductEvent(string Product, ProductEvent Event, DateTimeOffset ReceivedAt, string? SurveyMoment = null, string? SurveyStatus = null);

/// <summary>A survey the portal sends to a person because of a product event (WhatsApp, SMS or email: the senders come with those integrations).</summary>
public sealed record ProductSurveyRequest(string Product, string ContactId, string Moment, string Instrument, string QuestionSet, string? Language, string EventId);

public interface IProductSurveySender { Task<SendOutcome> SendAsync(ProductSurveyRequest r, CancellationToken ct = default); }
public sealed class NoProductSurveySender : IProductSurveySender
{
    public Task<SendOutcome> SendAsync(ProductSurveyRequest r, CancellationToken ct = default) => Task.FromResult(SendOutcome.NotConfigured);
}

public interface IProductEventStore
{
    /// <summary>False when this product already sent this event id (a replay): nothing is written.</summary>
    Task<bool> TryAddAsync(StoredProductEvent e, CancellationToken ct = default);
    Task<IReadOnlyList<StoredProductEvent>> ListAsync(string product, CancellationToken ct = default);
    /// <summary>Saves the survey decision on an event already stored.</summary>
    Task SaveAsync(StoredProductEvent e, CancellationToken ct = default);
}

/// <summary>
/// The events each product may send, what each puts on the person's timeline, and which survey it opens. PSI Wallet: the touchpoints decided
/// at the Wallet review of 19 Nov (v42.3 F35, the approved design's screen numbers in brackets) and the moments that become signals with no
/// survey (v42.4, "Signals, no survey"). Surveys: CES after the wallet is created (13), CSAT after the call with the advisor (48), CES after a
/// property is added (51); the NPS 30 days after the wallet was created, then yearly, is planned by the portal from wallet_created (not an
/// event of its own). A product or type not listed is refused, so a typo is caught at once.
/// </summary>
public static class ProductEventCatalog
{
    /// <summary>QuestionSet: the id of the product's question set in the setting survey_sets (data/surveyQuestions.ts).</summary>
    public sealed record EventDef(string Type, Bi Label, string? Moment = null, string? Instrument = null, string? QuestionSet = null, string Direction = "inbound");

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<EventDef>> Products = new Dictionary<string, IReadOnlyList<EventDef>>(StringComparer.Ordinal)
    {
        ["wl"] =
        [
            // touchpoints with a survey
            new("wallet_created", new Bi("Wallet: wallet created", "المحفظة: إنشاء المحفظة"), "digital_step", ContactPolicyRules.CsatCes, "setup"),
            new("advisor_call_completed", new Bi("Wallet: call with the advisor", "المحفظة: مكالمة مع المستشار"), "call_survey", ContactPolicyRules.CsatCes, "call"),
            new("property_added", new Bi("Wallet: property added", "المحفظة: إضافة عقار"), "digital_step", ContactPolicyRules.CsatCes, "addp"),
            // moments the portal watches for signals, no survey
            new("onboarding_started", new Bi("Wallet: setup started", "المحفظة: بدء الإعداد")),
            new("onboarding_step", new Bi("Wallet: setup step reached", "المحفظة: خطوة في الإعداد")),
            new("app_opened", new Bi("Wallet: opened", "المحفظة: فتح التطبيق")),
            new("call_requested", new Bi("Wallet: call with the advisor requested", "المحفظة: طلب مكالمة مع المستشار")),
            new("property_verified", new Bi("Wallet: property verified", "المحفظة: توثيق العقار")),
            new("document_uploaded", new Bi("Wallet: document uploaded", "المحفظة: رفع مستند")),
            new("document_verified", new Bi("Wallet: document verified", "المحفظة: توثيق المستند")),
            new("upload_failed", new Bi("Wallet: upload or scan failed", "المحفظة: فشل الرفع أو المسح")),
            new("viewing_requested", new Bi("Wallet: viewing requested", "المحفظة: طلب معاينة")),
            new("viewing_booked", new Bi("Wallet: viewing booked", "المحفظة: حجز موعد معاينة")),
            new("deal_started", new Bi("Wallet: deal started", "المحفظة: بدء صفقة")),
            new("listed_for_sale", new Bi("Wallet: listed for sale", "المحفظة: عرض للبيع")),
            new("deal_stage_changed", new Bi("Wallet: deal stage changed", "المحفظة: تقدّم مرحلة الصفقة")),
            new("crm_sync_failed", new Bi("Wallet: CRM sync failed", "المحفظة: فشلت المزامنة مع CRM"), Direction: "internal"),
        ],
    };

    public static EventDef? Find(string product, string type) =>
        Products.TryGetValue(product, out var list) ? list.FirstOrDefault(d => d.Type == type) : null;
}

/// <summary>
/// Receives a product's events (owner, 30 Nov: the product only sends events; the portal decides and sends the surveys). Idempotent on
/// (product, event id); each goes on the person's timeline; an event that opens a survey asks the contact policy (which reads the person's
/// invitations across every product) and, when the answer is yes, sends the survey through the sender and counts the invitation. Until a
/// sending channel is connected the survey stays "planned" on the event, never counted as sent. The app is only told the event was received.
/// </summary>
public sealed class ProductEventService(IProductEventStore store, IContactGate gate, InteractionsTimeline timeline, ICollectionStore collections, IClock clock,
    IProductSurveySender? sender = null)
{
    public const int MaxDataBytes = 8_192;

    public async Task<ServiceResult<ProductEventResult>> ReceiveAsync(string product, ProductEvent e, CancellationToken ct = default)
    {
        product = (product ?? "").Trim().ToLowerInvariant();
        if (!ProductEventCatalog.Products.ContainsKey(product)) return ServiceResult<ProductEventResult>.Fail(Failure.NotFound, $"'{product}' does not send events yet.");
        if (string.IsNullOrWhiteSpace(e.EventId) || e.EventId.Length > 100) return ServiceResult<ProductEventResult>.Fail(Failure.Invalid, "An event needs its own id (at most 100 characters).");
        var def = ProductEventCatalog.Find(product, e.Type ?? "");
        if (def is null)
            return ServiceResult<ProductEventResult>.Fail(Failure.Invalid, $"Unknown event '{e.Type}'. Known: {string.Join(", ", ProductEventCatalog.Products[product].Select(d => d.Type))}.");
        if (e.OccurredAt == default || e.OccurredAt > clock.UtcNow.AddMinutes(5)) return ServiceResult<ProductEventResult>.Fail(Failure.Invalid, "The event time is missing or in the future.");
        if (e.Language is not (null or "en" or "ar")) return ServiceResult<ProductEventResult>.Fail(Failure.Invalid, "The language is en or ar.");
        if (e.Platform is not (null or "web" or "ios" or "android")) return ServiceResult<ProductEventResult>.Fail(Failure.Invalid, "The platform is web, ios or android.");
        if (e.Data is { } d && d.GetRawText().Length > MaxDataBytes) return ServiceResult<ProductEventResult>.Fail(Failure.Invalid, "The event's extra data is too large.");

        var stored = new StoredProductEvent(product, e with { ContactId = e.ContactId?.Trim() }, clock.UtcNow, def.Moment);
        if (!await store.TryAddAsync(stored, ct)) return ServiceResult<ProductEventResult>.Ok(new ProductEventResult(true));

        var person = string.IsNullOrWhiteSpace(e.ContactId) ? default : await PersonAsync(e.ContactId.Trim(), ct);
        if (!string.IsNullOrWhiteSpace(e.ContactId))
            await timeline.AppendAsync(Line(product, e, def, person), $"product:{product}", ct);

        if (def.Moment is null) return ServiceResult<ProductEventResult>.Ok(new ProductEventResult(false));
        // an unidentified person is never surveyed (the same rule as every survey)
        if (string.IsNullOrWhiteSpace(e.ContactId))
        {
            await store.SaveAsync(stored with { SurveyStatus = "skipped:no_contact" }, ct);
            return ServiceResult<ProductEventResult>.Ok(new ProductEventResult(false));
        }
        // owner, 30 Nov: the person is matched in the CRM first (the people the portal holds from the CRM); not there, no survey
        if (!person.Found)
        {
            await store.SaveAsync(stored with { SurveyStatus = "skipped:not_in_crm" }, ct);
            return ServiceResult<ProductEventResult>.Ok(new ProductEventResult(false));
        }
        var candidate = new SurveyCandidate(e.ContactId.Trim(), product, def.Instrument!, def.Moment, e.EventId, e.OccurredAt);
        var decision = await gate.CheckAsync(candidate, ct);
        if (!decision.Send)
        {
            await store.SaveAsync(stored with { SurveyStatus = $"skipped:{Snake(decision.Reason)}" }, ct);
            return ServiceResult<ProductEventResult>.Ok(new ProductEventResult(false));
        }
        var outcome = await (sender ?? new NoProductSurveySender()).SendAsync(
            new ProductSurveyRequest(product, candidate.ContactId, def.Moment, def.Instrument!, def.QuestionSet ?? def.Moment, e.Language ?? person.Language, e.EventId), ct);
        if (outcome == SendOutcome.Sent) await gate.RecordSentAsync(candidate, null, ct);
        await store.SaveAsync(stored with { SurveyStatus = outcome == SendOutcome.Sent ? "sent" : "planned" }, ct);
        return ServiceResult<ProductEventResult>.Ok(new ProductEventResult(false));
    }

    /// <summary>The person's environment and language from the collection "persons", for an app that does not know them (the Wallet).</summary>
    private async Task<(bool Found, string? EnvId, string? Environment, string? Language)> PersonAsync(string contactId, CancellationToken ct)
    {
        var persons = await collections.GetAsync("persons", ct);
        if (persons?.Value is not { ValueKind: JsonValueKind.Array } list) return (false, null, null, null);
        static string? S(JsonElement o, string n) => o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        foreach (var p in list.EnumerateArray())
            if (p.ValueKind == JsonValueKind.Object && S(p, "id") == contactId) return (true, S(p, "envId"), S(p, "environment"), S(p, "language"));
        return (false, null, null, null);
    }

    private static string Snake(ContactReason r) => JsonNamingPolicy.SnakeCaseLower.ConvertName(r.ToString());

    /// <summary>The timeline line: same JSON as Interaction in React-Frontend/src/types/domain.ts. The channel is the product's own.</summary>
    private static JsonObject Line(string product, ProductEvent e, ProductEventCatalog.EventDef def, (bool Found, string? EnvId, string? Environment, string? Language) person)
    {
        var o = new JsonObject
        {
            ["id"] = $"i-{product}-{e.EventId}",
            ["personKey"] = e.ContactId!.Trim(),
            ["sourceRef"] = $"{product}-event-{e.EventId}",
            ["channel"] = product == "wl" ? "wallet" : "app",
            ["direction"] = def.Direction == "internal" ? "inbound" : def.Direction,
            ["occurredAt"] = e.OccurredAt.ToString("o"),
            ["product"] = product,
            ["environment"] = e.EnvId is { } env ? EnvName(env) : person.Environment ?? "",
            ["language"] = e.Language ?? person.Language ?? "en",
            ["reason"] = def.Label.En,
            ["problemFlags"] = new JsonArray(),
        };
        if (e.EnvId is { } id) o["envId"] = JsonSerializer.SerializeToNode(id, PsiJson.Create());
        else if (person.EnvId is { } pe) o["envId"] = pe;
        if (e.Data is { ValueKind: JsonValueKind.Object } data && data.TryGetProperty("reason", out var why) && why.ValueKind == JsonValueKind.String)
            o["outcome"] = why.GetString();
        return o;
    }

    private static string EnvName(EnvId env) => env switch
    {
        EnvId.Dub => "Dubai", EnvId.Auh => "Abu Dhabi", EnvId.Ast => "PSI Assets", _ => env.ToString(),
    };
}

/// <summary>
/// The person timeline is still the collection "interactions" (no engine of its own yet). A line is added on the server with the version
/// check (three tries when someone saved at the same moment), and the same id is never added twice.
/// </summary>
public sealed class InteractionsTimeline(ICollectionStore collections, IClock clock)
{
    public const string Collection = "interactions";

    public async Task<bool> AppendAsync(JsonObject line, string by, CancellationToken ct = default)
    {
        var id = line["id"]?.GetValue<string>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var doc = await collections.GetAsync(Collection, ct);
            var rows = doc?.Value is { ValueKind: JsonValueKind.Array } v ? JsonNode.Parse(v.GetRawText())!.AsArray() : [];
            if (id is not null && rows.Any(r => r?["id"]?.GetValue<string>() == id)) return false;
            rows.Add(line.DeepClone());
            var version = doc?.Version ?? 0;
            if (await collections.TrySaveAsync(new CollectionDoc(Collection, JsonSerializer.SerializeToElement(rows), version + 1, clock.UtcNow, by), version, ct)) return true;
        }
        return false;
    }
}
