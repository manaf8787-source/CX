using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PsiCx.Domain;
using PsiCx.Rules;
using PsiCx.Rules.Access;

namespace PsiCx.Application;

// PropX Property Management ↔ CX Portal: events in, surveys out, KPIs (spec PropX-Maintenance-CX-Integration-Backend-Spec.md).

public interface IPropxStore
{
    /// <summary>False when the event id was already received (a resend): nothing new is created.</summary>
    Task<bool> AddEventAsync(PropxEvent e, CancellationToken ct = default);
    Task UpdateEventAsync(PropxEvent e, CancellationToken ct = default);
    Task<IReadOnlyList<PropxEvent>> EventsAsync(CancellationToken ct = default);
    Task<PropxRequest?> GetRequestAsync(string reference, CancellationToken ct = default);
    Task UpsertRequestAsync(PropxRequest r, CancellationToken ct = default);
    Task<IReadOnlyList<PropxRequest>> RequestsAsync(CancellationToken ct = default);
    Task UpsertRecordAsync(PropxRecord r, CancellationToken ct = default);
    Task<IReadOnlyList<PropxRecord>> RecordsAsync(string kind, CancellationToken ct = default);
    Task AddSurveyAsync(PropxSurvey s, CancellationToken ct = default);
    Task UpdateSurveyAsync(PropxSurvey s, CancellationToken ct = default);
    Task<IReadOnlyList<PropxSurvey>> SurveysAsync(CancellationToken ct = default);
    Task UpsertSuppressionAsync(PropxSuppression s, CancellationToken ct = default);
    Task<IReadOnlyList<PropxSuppression>> SuppressionsAsync(CancellationToken ct = default);
    Task AppendLogAsync(PropxSendLog l, CancellationToken ct = default);
    Task<IReadOnlyList<PropxSendLog>> LogAsync(CancellationToken ct = default);
}

/// <summary>The UAE Do Not Call Registry check. Until the TDRA access exists nobody is blocked [Proposed]; the real check replaces this.</summary>
public interface IDncrRegistry { Task<bool> IsBlockedAsync(string mobile, CancellationToken ct = default); }
public sealed class NoDncrRegistry : IDncrRegistry { public Task<bool> IsBlockedAsync(string mobile, CancellationToken ct = default) => Task.FromResult(false); }

/// <summary>Sends one survey on one channel. Until WhatsApp, SMS and email are connected nothing is sent and the survey stays planned.</summary>
public interface IPropxSurveySender { Task<SendOutcome> SendAsync(PropxSurvey survey, ChannelId channel, CancellationToken ct = default); }
public sealed class NoPropxSurveySender : IPropxSurveySender { public Task<SendOutcome> SendAsync(PropxSurvey survey, ChannelId channel, CancellationToken ct = default) => Task.FromResult(SendOutcome.NotConfigured); }

/// <summary>The shared secret PropX signs its events with (Integrations:PropX:Secret, kept in the vault, never emailed).</summary>
public sealed record PropxOptions(string? Secret);

/// <summary>The six surveys: delay after the event, instruments, and which one wins when two are due together (spec 2 and 5.1).</summary>
public static class PropxCatalog
{
    public sealed record SurveyDef(string Code, string Trigger, TimeSpan Delay, IReadOnlyList<string> Instruments, int Priority, Bi Name);

    public static readonly IReadOnlyList<SurveyDef> Surveys =
    [
        new("S1", "repair.signed_off", TimeSpan.FromHours(2), ["csat", "ces"], 4, new Bi("Repair done", "إنجاز الصيانة")),
        new("S2", "amc_visit.completed", TimeSpan.FromHours(2), ["csat"], 7, new Bi("Planned maintenance visit", "زيارة الصيانة الدورية")),
        new("S3", "inspection.signed", TimeSpan.FromDays(3), ["ces", "csat"], 5, new Bi("Move-in", "الانتقال إلى الوحدة")),
        new("S4", "tenancy.renewed", TimeSpan.FromDays(7), ["nps", "ces"], 2, new Bi("Lease renewal", "تجديد عقد الإيجار")),
        new("S5", "deposit.refund_paid", TimeSpan.FromDays(2), ["csat", "nps"], 1, new Bi("Move-out and deposit", "الإخلاء واسترداد التأمين")),
        new("S6a", "agreement.activated", TimeSpan.FromDays(7), ["ces", "csat"], 6, new Bi("Owner: agreement start", "المالك: بدء الاتفاقية")),
        new("S6b", "agreement.renewed", TimeSpan.FromDays(7), ["nps", "csat"], 3, new Bi("Owner: agreement renewal", "المالك: تجديد الاتفاقية")),
    ];

    public static SurveyDef? ByCode(string code) => Surveys.FirstOrDefault(s => s.Code == code);

    /// <summary>Alerts 7 to 15: no survey, a signal for the CX team (category, kind).</summary>
    public static readonly IReadOnlyDictionary<string, (string Category, SignalKind Kind, Bi Label)> Alerts = new Dictionary<string, (string, SignalKind, Bi)>
    {
        ["repair.signoff_rejected"] = ("maintenance_work_not_accepted", SignalKind.Complaint, new Bi("Maintenance: work not accepted", "الصيانة: العمل غير مقبول")),
        ["repair.closed_after_rejection"] = ("maintenance_closed_unresolved", SignalKind.Complaint, new Bi("Maintenance: closed after a rejected sign-off", "الصيانة: أُغلق بعد رفض التوقيع")),
        ["repair.vendor_not_done"] = ("maintenance_vendor_not_done", SignalKind.Breach, new Bi("Maintenance: vendor not done again", "الصيانة: المورّد لم ينجز مجدداً")),
        ["repair.escalated"] = ("maintenance_escalated", SignalKind.Breach, new Bi("Maintenance: escalated (SLA breach)", "الصيانة: تصعيد (تجاوز اتفاقية الخدمة)")),
        ["owner_link.expired"] = ("maintenance_owner_link_expired", SignalKind.Breach, new Bi("Owner decision link expired", "انتهت صلاحية رابط قرار المالك")),
        ["inspection.tenant_disagreed"] = ("inspection_tenant_disagreed", SignalKind.Complaint, new Bi("Tenant disagreed with the inspection", "المستأجر لم يوافق على الفحص")),
        ["deposit.refund_overdue"] = ("deposit_refund_overdue", SignalKind.Breach, new Bi("Deposit refund overdue (30 days)", "تأخر استرداد التأمين (30 يوماً)")),
        ["amc_visit.missed"] = ("amc_visit_missed", SignalKind.Breach, new Bi("Planned maintenance visit missed", "فاتت زيارة الصيانة الدورية")),
        ["request.cancelled"] = ("maintenance_request_cancelled", SignalKind.Complaint, new Bi("Maintenance request cancelled", "أُلغي طلب الصيانة")),
    };

    public static readonly IReadOnlySet<string> SuppressionEvents = new HashSet<string> { "status.suppress", "status.unsuppress" };

    public static bool IsKnown(string type) => Surveys.Any(s => s.Trigger == type) || Alerts.ContainsKey(type) || SuppressionEvents.Contains(type);
}

public static class PropxRules
{
    public const int WindowStart = 9, WindowEnd = 21;

    /// <summary>Into 09:00 to 21:00 Gulf time: before 09:00 is 09:00 that day; from 21:00 it is 09:00 the next day (spec 2, 5.2).</summary>
    public static DateTimeOffset IntoWindow(DateTimeOffset t)
    {
        var wall = UaeTime.ToWall(t);
        if (wall.Hour < WindowStart) return UaeTime.ToUtc(wall.Date.AddHours(WindowStart));
        if (wall.Hour >= WindowEnd) return UaeTime.ToUtc(wall.Date.AddDays(1).AddHours(WindowStart));
        return t;
    }

    public static bool InWindow(DateTimeOffset t) { var h = UaeTime.ToWall(t).Hour; return h >= WindowStart && h < WindowEnd; }

    /// <summary>Spec 7.2: whose turn a request is in each PropX stage.</summary>
    public static string WaitingOn(string stage)
    {
        var s = stage.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        return s switch
        {
            "logged" or "new" => "staff",
            "quotation_requested" => "vendor",
            "awaiting_owner_approval" => "owner",
            "owner_rejected" => "staff",
            "owner_approved" or "work_order_raised" or "in_progress" or "rework" or "signoff_not_done_rework" => "vendor",
            "completed" or "signoff_awaiting" or "awaiting_signoff" => "tenant",
            "signoff_not_done_staff" or "staff_decision" => "staff",
            _ => "staff",
        };
    }

    /// <summary>CSAT and CES count 4 and 5 out of 5; NPS is promoters (9-10) minus detractors (0-6).</summary>
    public static double? TopTwoPct(IEnumerable<double> scores) { var l = scores.ToList(); return l.Count == 0 ? null : Math.Round(100.0 * l.Count(x => x >= 4) / l.Count, 1); }
    public static double? Nps(IEnumerable<double> scores) { var l = scores.ToList(); return l.Count == 0 ? null : Math.Round(100.0 * (l.Count(x => x >= 9) - l.Count(x => x <= 6)) / l.Count, 1); }

    /// <summary>A low score (CSAT or CES 1-2, NPS 0-6) creates a CX follow-up.</summary>
    public static bool IsLow(PropxAnswer a) => a.Score is { } v && (a.Item is "csat" or "ces" ? v <= 2 : a.Item == "nps" && v <= 6);

    public static readonly IReadOnlyList<string> VendorItems = ["vendor_on_time", "vendor_quality", "vendor_clean", "vendor_conduct"];
}

public sealed record PropxIngestResult(string EventId, bool Duplicate);

public sealed class PropxService(
    IPropxStore store, ISignalStore signals, IPropxSurveySender sender, IDncrRegistry dncr, AuditService audit, IClock clock, PropxOptions options,
    IContactGate? gate = null)
{
    /// <summary>29 Nov: the PropX survey as a contact-policy candidate (product pm; the moment of each survey code, spec part A 1.2).</summary>
    private static SurveyCandidate Candidate(PropxSurvey s) => new(s.ContactId, "pm",
        s.Instruments.Contains("nps") ? ContactPolicyRules.Nps : ContactPolicyRules.CsatCes,
        s.Code switch { "S1" => "maintenance_repair", "S2" => "amc_visit", "S3" => "move_in", "S4" => "lease_renewal", "S5" => "deposit_moveout", _ => "owner_agreement" },
        s.TriggerEventId, s.DueAt);

    private const string Page = "/settings/maintenance";
    private static readonly JsonSerializerOptions Json = PsiJson.Create();

    // ---- webhook -----------------------------------------------------------------------------------------------

    /// <summary>HMAC-SHA256 of the raw body with the shared secret, hex, optionally prefixed "sha256=". Compared in constant time.</summary>
    public bool SignatureOk(byte[] body, string? header)
    {
        if (string.IsNullOrEmpty(options.Secret) || string.IsNullOrWhiteSpace(header)) return false;
        var given = header.Trim();
        if (given.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase)) given = given[7..];
        byte[] expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(options.Secret), body);
        byte[] got;
        try { got = Convert.FromHexString(given); } catch (FormatException) { return false; }
        return CryptographicOperations.FixedTimeEquals(expected, got);
    }

    public static string Sign(string secret, byte[] body) => "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body)).ToLowerInvariant();

    /// <summary>Receive: check the signature, store the raw event first (once per event id), then process it.</summary>
    public async Task<ServiceResult<PropxIngestResult>> IngestAsync(byte[] body, string? signature, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(options.Secret)) return ServiceResult<PropxIngestResult>.Fail(Failure.Unauthenticated, "The PropX secret is not set on this server.");
        if (!SignatureOk(body, signature)) return ServiceResult<PropxIngestResult>.Fail(Failure.Unauthenticated, "Bad signature.");
        JsonElement root;
        try { root = JsonDocument.Parse(body).RootElement.Clone(); } catch (JsonException) { return ServiceResult<PropxIngestResult>.Fail(Failure.Invalid, "The body is not JSON."); }
        var id = Str(root, "event_id");
        var type = Str(root, "event_type");
        if (id is null || type is null) return ServiceResult<PropxIngestResult>.Fail(Failure.Invalid, "event_id and event_type are required.");
        if (!PropxCatalog.IsKnown(type)) return ServiceResult<PropxIngestResult>.Fail(Failure.Invalid, $"Unknown event type '{type}'.");
        if (!Enum.TryParse<EnvId>(Str(root, "environment"), true, out var env)) return ServiceResult<PropxIngestResult>.Fail(Failure.Invalid, "environment must be dub, auh, ast or ai.");
        var at = Time(root, "occurred_at") ?? clock.UtcNow;
        var ev = new PropxEvent(id, type, at, clock.UtcNow, env, root);
        if (!await store.AddEventAsync(ev, ct)) return ServiceResult<PropxIngestResult>.Ok(new PropxIngestResult(id, true));
        try
        {
            await ProcessAsync(ev, ct);
            await store.UpdateEventAsync(ev with { ProcessedAt = clock.UtcNow }, ct);
        }
        catch (Exception x) when (x is InvalidOperationException or JsonException or FormatException or KeyNotFoundException)
        {
            await store.UpdateEventAsync(ev with { Error = x.Message }, ct);
        }
        return ServiceResult<PropxIngestResult>.Ok(new PropxIngestResult(id, false));
    }

    // ---- processing (spec 9) -------------------------------------------------------------------------------------

    private async Task ProcessAsync(PropxEvent ev, CancellationToken ct)
    {
        var p = ev.Payload;
        await KeepRecordsAsync(ev, ct);

        if (ev.EventType == "status.suppress" || ev.EventType == "status.unsuppress")
        {
            await SuppressionAsync(ev, ct);
            return;
        }
        if (PropxCatalog.Alerts.TryGetValue(ev.EventType, out var alert))
        {
            // the vendor's "not done yet": the KPI always counts it, the alert only from the second time
            if (ev.EventType == "repair.vendor_not_done" && Int(Obj(p, "request"), "not_done_yet_count") < 2) return;
            await AlertAsync(ev, alert.Category, alert.Kind, alert.Label, ct);
            return;
        }
        var def = PropxCatalog.Surveys.FirstOrDefault(s => s.Trigger == ev.EventType);
        if (def is null) return;
        if (ev.EventType == "inspection.signed" && Str(Obj(p, "inspection"), "type") != "move_in") return;
        if (ev.EventType == "agreement.renewed") def = PropxCatalog.ByCode("S6b")!;
        // no survey on a request that was cancelled (spec 5.6)
        if (Time(Obj(p, "request"), "cancelled_at") is not null) return;
        await PlanAsync(ev, def, ct);
    }

    private async Task KeepRecordsAsync(PropxEvent ev, CancellationToken ct)
    {
        var p = ev.Payload;
        var req = Obj(p, "request");
        if (Str(req, "ref") is { } reference)
        {
            var old = await store.GetRequestAsync(reference, ct);
            var vendor = Obj(p, "vendor");
            var staff = Obj(p, "staff");
            var sla = Obj(req, "sla");
            var stages = (old?.Stages ?? []).ToList();
            if (Str(req, "stage") is { } stage && (stages.Count == 0 || stages[^1].Stage != stage))
                stages.Add(new PropxStage(stage, ev.OccurredAt, PropxRules.WaitingOn(stage)));
            var signoffs = (old?.Signoffs ?? []).ToList();
            var so = Obj(p, "signoff");
            if (Str(so, "result") is { } result)
            {
                var round = Int(so, "round") is > 0 and var r ? r : signoffs.Count + 1;
                signoffs.RemoveAll(x => x.Round == round);
                signoffs.Add(new PropxSignoff(round, result, Time(so, "answered_at") ?? ev.OccurredAt, Str(so, "note")));
            }
            await store.UpsertRequestAsync(new PropxRequest
            {
                Ref = reference, EnvId = ev.EnvId, UpdatedAt = clock.UtcNow,
                UnitId = Str(Obj(p, "unit"), "id") ?? old?.UnitId, PropertyId = Str(Obj(p, "unit"), "property_id") ?? old?.PropertyId,
                PropertyName = Str(Obj(p, "unit"), "property_name") ?? old?.PropertyName,
                Category = Str(req, "category") ?? old?.Category, Priority = Str(req, "priority") ?? old?.Priority,
                LoggedAt = Time(req, "logged_at") ?? old?.LoggedAt, FirstResponseAt = Time(req, "first_response_at") ?? old?.FirstResponseAt,
                CompletedAt = Time(req, "completed_at") ?? old?.CompletedAt, CancelledAt = Time(req, "cancelled_at") ?? old?.CancelledAt,
                RespondBy = Time(req, "respond_by") ?? old?.RespondBy, CompleteBy = Time(req, "complete_by") ?? old?.CompleteBy,
                SlaRespond = Str(sla, "respond") ?? old?.SlaRespond, SlaComplete = Str(sla, "complete") ?? old?.SlaComplete,
                Escalated = Bool(req, "escalated") ?? (ev.EventType == "repair.escalated" || (old?.Escalated ?? false)),
                ReworkCount = Int(req, "rework_count") ?? old?.ReworkCount ?? 0,
                NotDoneYetCount = Int(req, "not_done_yet_count") ?? old?.NotDoneYetCount ?? 0,
                VendorId = Str(vendor, "id") ?? old?.VendorId, VendorName = Str(vendor, "company_name") ?? old?.VendorName,
                PropertyManagerId = Str(Obj(staff, "property_manager"), "user_id") ?? old?.PropertyManagerId,
                CheckerId = Str(Obj(staff, "checker"), "user_id") ?? old?.CheckerId,
                OwnerDecision = Str(Obj(req, "owner_decision"), "result") ?? Str(req, "owner_decision") ?? old?.OwnerDecision,
                Stages = stages, Signoffs = signoffs.OrderBy(x => x.Round).ToList(),
            }, ct);
        }
        foreach (var kind in new[] { "inspection", "deposit", "amc_visit" })
        {
            var o = Obj(p, kind);
            if (o is not { ValueKind: JsonValueKind.Object } rec) continue;
            var id = Str(rec, "id");
            if (id is null && kind == "amc_visit" && Str(rec, "contract_id") is { } contract) id = $"{contract}:{Str(rec, "planned_date") ?? ev.EventId}";
            if (id is null && kind == "deposit") id = Str(Obj(p, "tenancy"), "id");
            id ??= ev.EventId;
            await store.UpsertRecordAsync(new PropxRecord(kind, id, ev.EnvId, rec, clock.UtcNow), ct);
        }
    }

    private async Task SuppressionAsync(PropxEvent ev, CancellationToken ct)
    {
        var p = ev.Payload;
        var s = Obj(p, "suppression");
        var reason = Str(s, "reason") ?? "collection";
        var caseRef = Str(s, "case_ref");
        var contacts = People(p).Where(x => x.Role == "tenant").Select(x => x.ContactId).Distinct().ToList();
        if (contacts.Count == 0 && Str(p, "contact_id") is { } only) contacts.Add(only);
        foreach (var contact in contacts)
        {
            if (ev.EventType == "status.suppress")
            {
                await store.UpsertSuppressionAsync(new PropxSuppression(contact, reason, caseRef, ev.EnvId, Time(s, "opened_at") ?? ev.OccurredAt, null), ct);
                // queued surveys for that person are cancelled now (spec 9.4)
                foreach (var q in (await store.SurveysAsync(ct)).Where(x => x.ContactId == contact && x.Status == PropxSurveyStatus.Planned))
                {
                    await store.UpdateSurveyAsync(q with { Status = PropxSurveyStatus.Cancelled, SkipReason = "skipped_suppressed" }, ct);
                    await LogAsync(q, "skipped_suppressed", null, ct);
                }
            }
            else
            {
                var open = (await store.SuppressionsAsync(ct)).Where(x => x.ContactId == contact && x.To is null && x.Reason == reason && (caseRef is null || x.CaseRef == caseRef));
                foreach (var o in open) await store.UpsertSuppressionAsync(o with { To = Time(s, "closed_at") ?? ev.OccurredAt }, ct);
            }
        }
        await audit.RecordSystemAsync("PropX", AuditKind.PropxSuppressionChanged,
            new Bi($"PropX {ev.EventType}: {reason} for {contacts.Count} contact(s)", $"PropX {ev.EventType}: {reason} لعدد {contacts.Count}"), Page, ct);
    }

    private async Task AlertAsync(PropxEvent ev, string category, SignalKind kind, Bi label, CancellationToken ct)
    {
        var p = ev.Payload;
        var person = People(p).FirstOrDefault(x => x.Role == "tenant") ?? People(p).FirstOrDefault();
        var vendor = Str(Obj(p, "vendor"), "id");
        var pm = Str(Obj(Obj(p, "staff"), "property_manager"), "user_id");
        // same vendor or same property manager: the "3 on the same agent" pattern rule (spec 3.2)
        var agent = vendor is not null ? $"vendor:{vendor}" : pm is not null ? $"pm:{pm}" : null;
        var signal = new Signal($"sg-propx-{ev.EventId}", kind, ProductId.Af, EnvLabel(ev.EnvId), ev.EnvId, category, ev.OccurredAt, false, person?.ContactId, agent, [ev.EventId]);
        if (await signals.AddAsync(signal, ct))
            await audit.RecordSystemAsync("PropX", AuditKind.PropxAlertCreated, new Bi($"PropX alert: {label.En} ({ev.EventId})", $"تنبيه PropX: {label.Ar} ({ev.EventId})"), "/actions", ct);
    }

    private sealed record Person(string ContactId, string Role, string? Name, string? Mobile, string? Email, string? Language);

    private static List<Person> People(JsonElement p)
    {
        var list = new List<Person>();
        if (Obj(p, "tenant") is { ValueKind: JsonValueKind.Object } t && Str(t, "contact_id") is { } tid)
            list.Add(new Person(tid, "tenant", Str(t, "name"), Str(t, "mobile"), Str(t, "email"), Str(t, "language")));
        if (p.TryGetProperty("owners", out var os) && os.ValueKind == JsonValueKind.Array)
            foreach (var o in os.EnumerateArray())
                if (Str(o, "contact_id") is { } oid && list.All(x => x.ContactId != oid))
                    list.Add(new Person(oid, "owner", Str(o, "name"), Str(o, "mobile"), Str(o, "email"), Str(o, "language")));
        return list;
    }

    /// <summary>Who gets the survey (spec 2): the signer for S1, the tenant or (vacant unit) each owner, each owner for S6.</summary>
    private static List<Person> Recipients(PropxEvent ev, PropxCatalog.SurveyDef def)
    {
        var people = People(ev.Payload);
        var tenants = people.Where(x => x.Role == "tenant").ToList();
        var owners = people.Where(x => x.Role == "owner").ToList();
        switch (def.Code)
        {
            case "S1":
                var by = Obj(ev.Payload, "answered_by");
                var signer = Str(by, "contact_id");
                if (Str(by, "role") is "tenant" or "owner" && signer is not null)
                    return people.Where(x => x.ContactId == signer).Take(1).DefaultIfEmpty(new Person(signer, Str(by, "role")!, Str(by, "name_as_signed"), null, null, null)).ToList();
                return tenants.Count > 0 ? tenants.Take(1).ToList() : owners;
            case "S2": return tenants.Count > 0 ? tenants.Take(1).ToList() : owners;
            case "S6a" or "S6b": return owners;
            default: return tenants.Take(1).ToList();
        }
    }

    private async Task PlanAsync(PropxEvent ev, PropxCatalog.SurveyDef def, CancellationToken ct)
    {
        var p = ev.Payload;
        var staff = Obj(p, "staff");
        var followUps = Obj(staff, "follow_up") is { ValueKind: JsonValueKind.Array } fu ? fu.EnumerateArray().Select(x => Str(x, "user_id")).OfType<string>().ToList() : null;
        var context = new PropxContext(
            Str(Obj(p, "request"), "ref"), Str(Obj(p, "tenancy"), "id"), Str(Obj(p, "agreement"), "number"),
            Str(Obj(p, "vendor"), "id"), Str(Obj(p, "vendor"), "company_name"), Str(Obj(staff, "property_manager"), "user_id"),
            Str(Obj(staff, "checker"), "user_id"), Str(Obj(p, "unit"), "property_id"), Str(Obj(p, "unit"), "property_name"), followUps);
        var due = PropxRules.IntoWindow(ev.OccurredAt + def.Delay);
        foreach (var who in Recipients(ev, def))
            await store.AddSurveyAsync(new PropxSurvey
            {
                Id = $"pxs-{ev.EventId}-{who.ContactId}", Code = def.Code, TriggerEventId = ev.EventId, EnvId = ev.EnvId,
                ContactId = who.ContactId, Name = who.Name, Mobile = who.Mobile, Email = who.Email, Language = who.Language, Role = who.Role,
                Instruments = def.Instruments, DueAt = due, Status = PropxSurveyStatus.Planned, Context = context,
            }, ct);
    }

    // ---- sending (spec 5): caps, hours, suppression, DNCR, contact; one per person when several are due ---------------

    /// <summary>Runs every few minutes (and from the CX side for a check). Returns how many were sent.</summary>
    public async Task<int> DispatchAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        if (!PropxRules.InWindow(now)) return 0;
        var all = await store.SurveysAsync(ct);
        var due = all.Where(s => s.Status == PropxSurveyStatus.Planned && s.DueAt <= now).ToList();
        var suppressions = await store.SuppressionsAsync(ct);
        var sent = 0;
        foreach (var group in due.GroupBy(s => s.ContactId))
        {
            PropxSurvey first;
            if (gate is null)
            {
                var ordered = group.OrderBy(s => PropxCatalog.ByCode(s.Code)?.Priority ?? 9).ThenBy(s => s.DueAt).ToList();
                first = ordered[0];
                foreach (var other in ordered.Skip(1)) await SkipAsync(other, "skipped_cap", ct); // two due together: send one
                if (suppressions.Any(x => x.ContactId == first.ContactId && x.To is null)) { await SkipAsync(first, "skipped_suppressed", ct); continue; }
                if (CapReached(all, first, now)) { await SkipAsync(first, "skipped_cap", ct); continue; }
            }
            else
            {
                // 29 Nov: the contact policy decides (all products, priority order, queue): the losers stay planned until queueDays, then drop
                if (suppressions.Any(x => x.ContactId == group.Key && x.To is null))
                {
                    foreach (var s in group) { await SkipAsync(s, "skipped_suppressed", ct); await gate.LogSkipAsync(Candidate(s), ContactReason.Suppressed, ct); }
                    continue;
                }
                var result = await gate.CompeteAsync(group.Select(s => (Candidate(s), s.DueAt)).ToList(), ct);
                foreach (var (c, reason) in result.Dropped)
                    if (group.FirstOrDefault(s => s.TriggerEventId == c.EventId && Candidate(s).Moment == c.Moment) is { } lost)
                        await SkipAsync(lost, reason == ContactReason.QueueExpired ? "skipped_queue_expired" : $"skipped_{System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(reason.ToString())}", ct);
                if (result.Send is not { } win) continue;
                first = group.First(s => s.TriggerEventId == win.EventId && Candidate(s).Moment == win.Moment);
            }
            var channels = new List<ChannelId>();
            if (!string.IsNullOrWhiteSpace(first.Mobile) && !await dncr.IsBlockedAsync(first.Mobile, ct)) channels.AddRange([ChannelId.Whatsapp, ChannelId.Sms]);
            if (!string.IsNullOrWhiteSpace(first.Email)) channels.Add(ChannelId.Email);
            if (channels.Count == 0)
            {
                await SkipAsync(first, string.IsNullOrWhiteSpace(first.Mobile) && string.IsNullOrWhiteSpace(first.Email) ? "skipped_no_contact" : "skipped_dncr", ct);
                if (gate is not null) await gate.LogSkipAsync(Candidate(first), string.IsNullOrWhiteSpace(first.Mobile) && string.IsNullOrWhiteSpace(first.Email) ? ContactReason.NoContact : ContactReason.Dncr, ct);
                continue;
            }
            foreach (var ch in channels)
            {
                var outcome = await sender.SendAsync(first, ch, ct);
                if (outcome == SendOutcome.NotConfigured) break; // nothing connected yet: it stays planned, never marked sent
                if (outcome != SendOutcome.Sent) continue;
                var done = first with { Status = PropxSurveyStatus.Sent, SentAt = now, Channel = ch };
                await store.UpdateSurveyAsync(done, ct);
                if (gate is not null) await gate.RecordSentAsync(Candidate(first), ch.ToString().ToLowerInvariant(), ct);
                await LogAsync(done, "sent", ch, ct);
                await audit.RecordSystemAsync("PropX", AuditKind.PropxSurveySent, new Bi($"PropX survey {done.Code} sent by {ch}", $"أُرسل استبيان PropX {done.Code} عبر {ch}"), Page, ct);
                sent++;
                break;
            }
        }
        return sent;
    }

    /// <summary>CSAT and CES at most once in 30 days per person; NPS at most once in 90 (spec 5.1, the same person as tenant and owner is one person).</summary>
    private static bool CapReached(IReadOnlyList<PropxSurvey> all, PropxSurvey s, DateTimeOffset now)
    {
        var mine = all.Where(x => x.ContactId == s.ContactId && x.Id != s.Id && x.SentAt is not null).ToList();
        bool Within(string instrument, int days) => mine.Any(x => x.Instruments.Contains(instrument) && now - x.SentAt!.Value < TimeSpan.FromDays(days));
        var nps = s.Instruments.Contains("nps") && Within("nps", 90);
        var light = s.Instruments.Any(i => i is "csat" or "ces") && (Within("csat", 30) || Within("ces", 30));
        return nps || light;
    }

    private async Task SkipAsync(PropxSurvey s, string reason, CancellationToken ct)
    {
        await store.UpdateSurveyAsync(s with { Status = PropxSurveyStatus.Skipped, SkipReason = reason }, ct);
        await LogAsync(s, reason, null, ct);
        await audit.RecordSystemAsync("PropX", AuditKind.PropxSurveySkipped, new Bi($"PropX survey {s.Code} skipped: {reason}", $"تُخطّي استبيان PropX {s.Code}: {reason}"), Page, ct);
    }

    private Task LogAsync(PropxSurvey s, string outcome, ChannelId? ch, CancellationToken ct)
        => store.AppendLogAsync(new PropxSendLog($"pxl-{s.Id}-{outcome}-{clock.UtcNow.ToUnixTimeMilliseconds()}", s.Id, s.Code, s.ContactId, outcome, clock.UtcNow, ch), ct);

    // ---- answers -------------------------------------------------------------------------------------------------

    /// <summary>
    /// The answers to one survey (from the survey page; until it exists, the CX side can record them) [Proposed]. A low score raises a
    /// CX follow-up signal (call, interview or mystery shopper scenario); vendor items feed the vendor's customer score.
    /// </summary>
    public async Task<ServiceResult<PropxSurvey>> AnswerAsync(Actor? actor, string surveyId, IReadOnlyList<PropxAnswer> answers, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<PropxSurvey>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (actor.Role is not (RoleId.Cxmgr or RoleId.Cxteam)) return ServiceResult<PropxSurvey>.Fail(Failure.Forbidden, "Only the CX side records answers for now.");
        var s = (await store.SurveysAsync(ct)).FirstOrDefault(x => x.Id == surveyId);
        if (s is null) return ServiceResult<PropxSurvey>.Fail(Failure.NotFound, "Survey not found.");
        if (s.Status == PropxSurveyStatus.Answered) return ServiceResult<PropxSurvey>.Fail(Failure.Conflict, "This survey is already answered.");
        foreach (var a in answers)
        {
            var max = a.Item == "nps" ? 10 : 5;
            var min = a.Item == "nps" ? 0 : 1;
            if (a.Score is { } v && (v < min || v > max)) return ServiceResult<PropxSurvey>.Fail(Failure.Invalid, $"{a.Item} is {min} to {max}.");
        }
        var done = s with { Status = PropxSurveyStatus.Answered, Answers = answers, AnsweredAt = clock.UtcNow };
        await store.UpdateSurveyAsync(done, ct);
        if (answers.Any(PropxRules.IsLow))
        {
            var agent = s.Context.VendorId is { } v ? $"vendor:{v}" : s.Context.PropertyManagerId is { } pm ? $"pm:{pm}" : null;
            await signals.AddAsync(new Signal($"sg-propx-low-{s.Id}", SignalKind.LowScore, ProductId.Af, EnvLabel(s.EnvId), s.EnvId,
                $"maintenance_low_score_{s.Code.ToLowerInvariant()}", clock.UtcNow, false, s.ContactId, agent, [s.TriggerEventId]), ct);
        }
        return ServiceResult<PropxSurvey>.Ok(done);
    }

    // ---- reads (spec 10) -----------------------------------------------------------------------------------------

    public sealed record KpiFilter(EnvId? Env, DateTimeOffset? From, DateTimeOffset? To, string? Priority, string? Vendor, string? Pm);
    public sealed record VendorRow(string VendorId, string? Name, int Requests, int NotDoneYet, int Escalated, int MissedAmc, double? CustomerScore);
    public sealed record SurveyRow(string Code, Bi Name, int Planned, int Sent, int Answered, int Skipped, double? CsatPct, double? CesPct, double? Nps);
    public sealed record Kpis(
        int Requests, double? RespondOnTimePct, double? CompleteOnTimePct, int Escalated, double? FirstTimeFixPct, double? ReworkPct,
        IReadOnlyDictionary<string, double> WaitingHoursByParty, int ExpiredOwnerLinks, double? AvgRefundDays, int RefundsOverdue, double? DepositDisputePct,
        double? InspectionDisagreementPct, double? AmcAttendancePct, IReadOnlyList<VendorRow> Vendors, IReadOnlyList<SurveyRow> Surveys);

    private ServiceResult<EnvScope> Gate(Actor? actor, EnvId? env)
    {
        if (actor is null) return ServiceResult<EnvScope>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!PageAccess.CanAccessPath(actor.Role, Page) && actor.Role is not (RoleId.Cxmgr or RoleId.Cxteam))
            return ServiceResult<EnvScope>.Fail(Failure.Forbidden, "The maintenance pages are not open to this role.");
        return EnvAccess.Effective(actor, env);
    }

    public async Task<ServiceResult<Kpis>> KpisAsync(Actor? actor, KpiFilter f, CancellationToken ct = default)
    {
        var scope = Gate(actor, f.Env);
        if (!scope.IsOk) return ServiceResult<Kpis>.Fail(scope.Error!.Value, scope.Message!);
        bool InPeriod(DateTimeOffset? t) => t is null || ((f.From is null || t >= f.From) && (f.To is null || t <= f.To));
        var reqs = (await store.RequestsAsync(ct)).Where(r => scope.Value.Includes(r.EnvId) && InPeriod(r.LoggedAt)
            && (f.Priority is null || r.Priority == f.Priority) && (f.Vendor is null || r.VendorId == f.Vendor) && (f.Pm is null || r.PropertyManagerId == f.Pm)).ToList();
        double? Pct(int part, int whole) => whole == 0 ? null : Math.Round(100.0 * part / whole, 1);

        var respond = reqs.Where(r => r.SlaRespond is not null).ToList();
        var complete = reqs.Where(r => r.SlaComplete is not null).ToList();
        var signedOff = reqs.Where(r => r.Signoffs.Any(s => s.Result == "approved")).ToList();
        var completed = reqs.Where(r => r.CompletedAt is not null).ToList();
        var now = clock.UtcNow;
        var waiting = new Dictionary<string, double> { ["staff"] = 0, ["vendor"] = 0, ["owner"] = 0, ["tenant"] = 0 };
        foreach (var r in reqs)
            for (var i = 0; i < r.Stages.Count; i++)
            {
                var end = i + 1 < r.Stages.Count ? r.Stages[i + 1].From : r.CompletedAt ?? r.CancelledAt ?? now;
                if (end > r.Stages[i].From) waiting[r.Stages[i].WaitingOn] = Math.Round(waiting.GetValueOrDefault(r.Stages[i].WaitingOn) + (end - r.Stages[i].From).TotalHours, 1);
            }
        var events = (await store.EventsAsync(ct)).Where(e => scope.Value.Includes(e.EnvId) && InPeriod(e.OccurredAt)).ToList();
        var deposits = (await store.RecordsAsync("deposit", ct)).Where(r => scope.Value.Includes(r.EnvId)).ToList();
        var refundDays = deposits.Select(d => (Date(d.Data, "settlement_date"), Date(d.Data, "refund_paid_date"))).Where(x => x.Item1 is not null && x.Item2 is not null)
            .Select(x => (x.Item2!.Value - x.Item1!.Value).TotalDays).ToList();
        var inspections = (await store.RecordsAsync("inspection", ct)).Where(r => scope.Value.Includes(r.EnvId) && Bool(r.Data, "tenant_agreed") is not null).ToList();
        var amc = (await store.RecordsAsync("amc_visit", ct)).Where(r => scope.Value.Includes(r.EnvId)).ToList();
        var amcDone = amc.Count(a => Str(a.Data, "status") == "done");
        var amcMissed = amc.Count(a => Str(a.Data, "status") == "missed");
        var surveys = (await store.SurveysAsync(ct)).Where(s => scope.Value.Includes(s.EnvId) && InPeriod(s.DueAt)
            && (f.Vendor is null || s.Context.VendorId == f.Vendor) && (f.Pm is null || s.Context.PropertyManagerId == f.Pm)).ToList();

        IEnumerable<double> Scores(IEnumerable<PropxSurvey> ss, string item) => ss.SelectMany(s => s.Answers).Where(a => a.Item == item && a.Score is not null).Select(a => a.Score!.Value);
        var vendorIds = reqs.Select(r => r.VendorId).Concat(surveys.Select(s => s.Context.VendorId)).OfType<string>().Distinct();
        var vendors = vendorIds.Select(v =>
        {
            var vr = reqs.Where(r => r.VendorId == v).ToList();
            var items = surveys.Where(s => s.Context.VendorId == v).SelectMany(s => s.Answers).Where(a => PropxRules.VendorItems.Contains(a.Item) && a.Score is not null).Select(a => a.Score!.Value).ToList();
            return new VendorRow(v, vr.Select(r => r.VendorName).FirstOrDefault(n => n is not null) ?? surveys.FirstOrDefault(s => s.Context.VendorId == v)?.Context.VendorName,
                vr.Count, vr.Sum(r => r.NotDoneYetCount), vr.Count(r => r.Escalated),
                events.Count(e => e.EventType == "amc_visit.missed" && Str(Obj(e.Payload, "vendor"), "id") == v),
                items.Count == 0 ? null : Math.Round(items.Average(), 2));
        }).OrderBy(v => v.VendorId).ToList();
        var surveyRows = PropxCatalog.Surveys.Select(d =>
        {
            var ss = surveys.Where(s => s.Code == d.Code).ToList();
            var answered = ss.Where(s => s.Status == PropxSurveyStatus.Answered).ToList();
            return new SurveyRow(d.Code, d.Name, ss.Count(s => s.Status == PropxSurveyStatus.Planned), ss.Count(s => s.SentAt is not null), answered.Count,
                ss.Count(s => s.Status is PropxSurveyStatus.Skipped or PropxSurveyStatus.Cancelled),
                PropxRules.TopTwoPct(Scores(answered, "csat")), PropxRules.TopTwoPct(Scores(answered, "ces")), PropxRules.Nps(Scores(answered, "nps")));
        }).ToList();

        return ServiceResult<Kpis>.Ok(new Kpis(
            reqs.Count, Pct(respond.Count(r => r.SlaRespond == "met"), respond.Count), Pct(complete.Count(r => r.SlaComplete == "met"), complete.Count),
            reqs.Count(r => r.Escalated),
            Pct(signedOff.Count(r => r.Signoffs.OrderBy(s => s.Round).First().Result == "approved"), signedOff.Count),
            Pct(completed.Count(r => r.ReworkCount >= 1), completed.Count), waiting,
            events.Count(e => e.EventType == "owner_link.expired"),
            refundDays.Count == 0 ? null : Math.Round(refundDays.Average(), 1), events.Count(e => e.EventType == "deposit.refund_overdue"),
            Pct(deposits.Count(d => Bool(d.Data, "disputed") == true), deposits.Count),
            Pct(inspections.Count(i => Bool(i.Data, "tenant_agreed") == false), inspections.Count),
            Pct(amcDone, amcDone + amcMissed), vendors, surveyRows));
    }

    public async Task<ServiceResult<object>> RequestAsync(Actor? actor, string reference, CancellationToken ct = default)
    {
        var scope = Gate(actor, null);
        if (!scope.IsOk) return ServiceResult<object>.Fail(scope.Error!.Value, scope.Message!);
        var r = await store.GetRequestAsync(reference, ct);
        if (r is null || !scope.Value.Includes(r.EnvId)) return ServiceResult<object>.Fail(Failure.NotFound, "Request not found.");
        var surveys = (await store.SurveysAsync(ct)).Where(s => s.Context.RequestRef == reference).Select(Public).ToList();
        return ServiceResult<object>.Ok(new { request = r, surveys });
    }

    public async Task<ServiceResult<IReadOnlyList<object>>> SurveysAsync(Actor? actor, EnvId? env, string? code, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct = default)
    {
        var scope = Gate(actor, env);
        if (!scope.IsOk) return ServiceResult<IReadOnlyList<object>>.Fail(scope.Error!.Value, scope.Message!);
        var list = (await store.SurveysAsync(ct)).Where(s => scope.Value.Includes(s.EnvId) && (code is null || s.Code == code)
            && (from is null || s.DueAt >= from) && (to is null || s.DueAt <= to)).OrderByDescending(s => s.DueAt).Select(Public).ToList();
        return ServiceResult<IReadOnlyList<object>>.Ok(list);
    }

    /// <summary>Mobile and email are used only to send; the lists never show them [Proposed].</summary>
    private static object Public(PropxSurvey s) => s with { Mobile = null, Email = null };

    public async Task<ServiceResult<IReadOnlyList<Signal>>> AlertsAsync(Actor? actor, EnvId? env, string? category, CancellationToken ct = default)
    {
        var scope = Gate(actor, env);
        if (!scope.IsOk) return ServiceResult<IReadOnlyList<Signal>>.Fail(scope.Error!.Value, scope.Message!);
        var list = (await signals.ListAsync(ct)).Where(s => s.Id.StartsWith("sg-propx-", StringComparison.Ordinal) && scope.Value.Includes(s.EnvId)
            && (category is null || s.Category == category)).OrderByDescending(s => s.OccurredAt).ToList();
        return ServiceResult<IReadOnlyList<Signal>>.Ok(list);
    }

    public sealed record Status(DateTimeOffset? LastEventAt, int EventsToday, int Errors, bool Late, bool SecretSet, int Planned, int Suppressed);

    public async Task<ServiceResult<Status>> StatusAsync(Actor? actor, CancellationToken ct = default)
    {
        var scope = Gate(actor, null);
        if (!scope.IsOk) return ServiceResult<Status>.Fail(scope.Error!.Value, scope.Message!);
        var events = await store.EventsAsync(ct);
        var last = events.Count == 0 ? (DateTimeOffset?)null : events.Max(e => e.ReceivedAt);
        var today = UaeTime.ToWall(clock.UtcNow).Date;
        return ServiceResult<Status>.Ok(new Status(last, events.Count(e => UaeTime.ToWall(e.ReceivedAt).Date == today), events.Count(e => e.Error is not null),
            last is null || clock.UtcNow - last > TimeSpan.FromHours(1), !string.IsNullOrEmpty(options.Secret),
            (await store.SurveysAsync(ct)).Count(s => s.Status == PropxSurveyStatus.Planned), (await store.SuppressionsAsync(ct)).Count(s => s.To is null)));
    }

    public async Task<ServiceResult<object>> JourneyAsync(Actor? actor, EnvId? env, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct = default)
    {
        var k = await KpisAsync(actor, new KpiFilter(env, from, to, null, null, null), ct);
        if (!k.IsOk) return ServiceResult<object>.Fail(k.Error!.Value, k.Message!);
        var scope = Gate(actor, env).Value;
        var stageCounts = (await store.RequestsAsync(ct)).Where(r => scope.Includes(r.EnvId) && r.Stages.Count > 0)
            .GroupBy(r => r.Stages[^1].Stage).ToDictionary(g => g.Key, g => g.Count());
        return ServiceResult<object>.Ok(new { stages = stageCounts, waitingHoursByParty = k.Value!.WaitingHoursByParty });
    }

    // ---- JSON helpers -------------------------------------------------------------------------------------------------

    private static JsonElement Obj(JsonElement o, string name) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) ? v : default;
    private static string? Str(JsonElement o, string name) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;
    private static int? Int(JsonElement o, string name) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
    private static bool? Bool(JsonElement o, string name) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    private static DateTimeOffset? Time(JsonElement o, string name) => Str(o, name) is { } s && DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : null;
    private static DateTimeOffset? Date(JsonElement o, string name) => Time(o, name);
    private static string EnvLabel(EnvId e) => e switch { EnvId.Dub => "Dubai", EnvId.Auh => "Abu Dhabi", EnvId.Ast => "PSI Assets", _ => "PSI-AI" };
}
