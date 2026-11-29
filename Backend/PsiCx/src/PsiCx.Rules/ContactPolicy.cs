namespace PsiCx.Rules;

/// <summary>
/// Survey contact policy (29 Nov, owner; Survey-Contact-Policy-Backend-Spec.md part A): how often one person may be asked, across every
/// PSI product. Replaces the single caps rule_survey_csat_cap / rule_survey_nps_cap. Same shape and same decision as the frontend's
/// data/contactPolicy.ts and utils/contactPolicy.ts. Pure: the caller gives the person's invitation history and the clock.
/// </summary>
public sealed record ContactProductRule(string Product, int CsatCesDays, int NpsDays, int SamplePct);

public sealed record ContactPolicy(
    int MaxInvites, int WindowDays, int MinGapDays, int BrandNpsDays, int QueueDays, int LateEventHours,
    bool ExemptReminders, bool ExemptInApp, bool RecoveryAlwaysOnce,
    IReadOnlyList<ContactProductRule> Products, IReadOnlyList<string> Priorities);

/// <summary>A counted or exempt survey invitation already sent to a person. Kind: invite, reminder or in_app.</summary>
public sealed record SurveyInvitation(
    string Id, string ContactId, string Product, string Instrument, string Moment, string Kind, string EventId, DateTimeOffset SentAt, string? Channel);

/// <summary>A survey that wants to go to a person now. MomentAt: when the moment happened (for late events after an outage).</summary>
public sealed record SurveyCandidate(string ContactId, string Product, string Instrument, string Moment, string EventId, DateTimeOffset MomentAt, string Kind = "invite");

public enum ContactReason
{
    Sent, SampledOut, GlobalCap, MinGap, ProductCap, BrandNpsCap, QueueExpired, LateEvent, Suppressed, Dncr, NoContact, OutsideHoursQueued,
    /// <summary>The same event already got its survey (a replay, or a second recovery re-survey for one complaint).</summary>
    Duplicate,
    /// <summary>Lost to a higher-priority survey due at the same time; waits in the queue.</summary>
    Queued,
}

public sealed record ContactDecision(bool Send, ContactReason Reason)
{
    public static readonly ContactDecision Yes = new(true, ContactReason.Sent);
    public static ContactDecision No(ContactReason r) => new(false, r);
}

public static class ContactPolicyRules
{
    public const string CsatCes = "csat_ces";
    public const string Nps = "nps";
    public const string Recovery = "recovery_resurvey";
    public const string BrandNps = "brand_nps";

    public static readonly IReadOnlyList<string> Products = ["re", "af", "pm", "cl", "to", "ev", "wl"];

    /// <summary>The moments (spec 1.2) with their names; the default priority is this order.</summary>
    public static readonly IReadOnlyList<(string Id, string En, string Ar)> Moments =
    [
        (Recovery, "Re-survey after a closed complaint", "إعادة الاستبيان بعد إغلاق شكوى"),
        ("nps_milestone", "NPS after a completed transaction", "NPS بعد معاملة مكتملة"),
        ("deposit_moveout", "Move-out and deposit refund", "الإخلاء واسترداد التأمين"),
        ("owner_agreement", "Owner: management agreement", "المالك: اتفاقية الإدارة"),
        ("maintenance_repair", "Repair done", "إنجاز الصيانة"),
        ("lease_renewal", "Lease renewal", "تجديد عقد الإيجار"),
        ("move_in", "Move-in", "الاستلام"),
        ("tour_end", "End of a tour", "نهاية الجولة"),
        ("call_survey", "After a call", "بعد مكالمة"),
        ("amc_visit", "Planned maintenance visit", "زيارة الصيانة الدورية"),
        ("digital_step", "After a digital step", "بعد خطوة رقمية"),
        ("silence_why", "\"What stopped you?\"", "«ما الذي أوقفك؟»"),
        (BrandNps, "PSI brand NPS", "NPS عن PSI كشركة"),
    ];

    public static readonly ContactPolicy Default = new(
        MaxInvites: 4, WindowDays: 30, MinGapDays: 7, BrandNpsDays: 180, QueueDays: 3, LateEventHours: 48,
        ExemptReminders: true, ExemptInApp: true, RecoveryAlwaysOnce: true,
        Products: Products.Select(p => new ContactProductRule(p, 30, 90, p is "to" or "ev" ? 50 : 100)).ToList(),
        Priorities: Moments.Select(m => m.Id).ToList());

    /// <summary>The problems that stop a policy from being saved (spec 1 ranges). Empty when it is fine.</summary>
    public static IReadOnlyList<string> Validate(ContactPolicy p)
    {
        var o = new List<string>();
        if (p.MaxInvites is < 1 or > 20) o.Add("maxInvites is 1 to 20.");
        if (p.WindowDays is < 7 or > 365) o.Add("windowDays is 7 to 365.");
        if (p.MinGapDays < 0 || p.MinGapDays > p.WindowDays) o.Add("minGapDays is 0 to windowDays.");
        if (p.BrandNpsDays is < 30 or > 730) o.Add("brandNpsDays is 30 to 730.");
        if (p.QueueDays is < 0 or > 14) o.Add("queueDays is 0 to 14.");
        if (p.LateEventHours is < 1 or > 168) o.Add("lateEventHours is 1 to 168.");
        var products = p.Products ?? [];
        foreach (var r in products)
        {
            if (!Products.Contains(r.Product)) o.Add($"'{r.Product}' is not a product.");
            else if (r.CsatCesDays is < 1 or > 365 || r.NpsDays is < 30 or > 365 || r.SamplePct is < 1 or > 100)
                o.Add($"Product {r.Product}: CSAT/CES 1 to 365 days, NPS 30 to 365 days, sample 1 to 100 %.");
        }
        if (products.Select(r => r.Product).Distinct().Count() != products.Count) o.Add("A product is listed twice.");
        var pr = p.Priorities ?? [];
        if (pr.Count != Moments.Count || pr.Distinct().Count() != pr.Count || pr.Any(m => Moments.All(x => x.Id != m)))
            o.Add("The priority list has every moment exactly once.");
        return o;
    }

    /// <summary>Deterministic 0–99 bucket of an event id (FNV-1a), so a replayed event gets the same sampling answer.</summary>
    public static int SampleBucket(string eventId)
    {
        unchecked
        {
            uint h = 2166136261;
            foreach (var ch in eventId ?? "") { h ^= ch; h *= 16777619; }
            return (int)(h % 100);
        }
    }

    public static bool Counts(ContactPolicy p, SurveyInvitation i) =>
        !(i.Kind == "reminder" && p.ExemptReminders) && !(i.Kind == "in_app" && p.ExemptInApp);

    /// <summary>A moment older than lateEventHours when it is first processed is dropped, never surveyed late (spec 2.1).</summary>
    public static bool IsLate(ContactPolicy p, DateTimeOffset momentAt, DateTimeOffset now) => now - momentAt > TimeSpan.FromHours(p.LateEventHours);

    /// <summary>The send decision, spec section 2, checked at send time. `history` is this person's invitations (any order).</summary>
    public static ContactDecision Decide(ContactPolicy p, SurveyCandidate c, IReadOnlyList<SurveyInvitation> history, DateTimeOffset now)
    {
        // a replayed event, or a second re-survey for the same closed complaint
        if (history.Any(h => h.EventId == c.EventId && h.Moment == c.Moment && h.Kind != "reminder")) return ContactDecision.No(ContactReason.Duplicate);
        if (c.Moment == Recovery && p.RecoveryAlwaysOnce) return ContactDecision.Yes;
        var rule = p.Products.FirstOrDefault(r => r.Product == c.Product);
        if (rule is not null && SampleBucket(c.EventId) >= rule.SamplePct) return ContactDecision.No(ContactReason.SampledOut);

        var exemptNow = c.Kind == "in_app" && p.ExemptInApp;
        var counted = history.Where(h => Counts(p, h)).ToList();
        if (!exemptNow)
        {
            if (counted.Count(h => h.SentAt > now - TimeSpan.FromDays(p.WindowDays)) >= p.MaxInvites) return ContactDecision.No(ContactReason.GlobalCap);
            if (counted.Count > 0 && now - counted.Max(h => h.SentAt) < TimeSpan.FromDays(p.MinGapDays)) return ContactDecision.No(ContactReason.MinGap);
        }
        if (c.Moment == BrandNps)
            return history.Any(h => h.Moment == BrandNps && h.SentAt > now - TimeSpan.FromDays(p.BrandNpsDays)) ? ContactDecision.No(ContactReason.BrandNpsCap) : ContactDecision.Yes;
        if (rule is not null)
        {
            var days = c.Instrument == Nps ? rule.NpsDays : rule.CsatCesDays;
            if (history.Any(h => h.Product == c.Product && h.Instrument == c.Instrument && h.Moment != Recovery && h.Kind != "reminder" && h.SentAt > now - TimeSpan.FromDays(days)))
                return ContactDecision.No(ContactReason.ProductCap);
        }
        return ContactDecision.Yes;
    }

    /// <summary>Rank of a moment in the priority list (lower goes first; an unknown moment goes last).</summary>
    public static int Rank(ContactPolicy p, string moment)
    {
        var i = p.Priorities.ToList().IndexOf(moment);
        return i < 0 ? int.MaxValue : i;
    }

    /// <summary>A readable diff for the audit log (spec 5): changed numbers old → new, changed product rows, the new priority order.</summary>
    public static string Diff(ContactPolicy? before, ContactPolicy after)
    {
        var b = before ?? Default;
        var parts = new List<string>();
        void N(string name, object o, object n) { if (!Equals(o, n)) parts.Add($"{name}: {o} → {n}"); }
        N("maxInvites", b.MaxInvites, after.MaxInvites);
        N("windowDays", b.WindowDays, after.WindowDays);
        N("minGapDays", b.MinGapDays, after.MinGapDays);
        N("brandNpsDays", b.BrandNpsDays, after.BrandNpsDays);
        N("queueDays", b.QueueDays, after.QueueDays);
        N("lateEventHours", b.LateEventHours, after.LateEventHours);
        N("exemptReminders", b.ExemptReminders, after.ExemptReminders);
        N("exemptInApp", b.ExemptInApp, after.ExemptInApp);
        N("recoveryAlwaysOnce", b.RecoveryAlwaysOnce, after.RecoveryAlwaysOnce);
        foreach (var r in after.Products)
        {
            var o = b.Products.FirstOrDefault(x => x.Product == r.Product);
            if (o != r) parts.Add($"{r.Product}: CSAT/CES {r.CsatCesDays}d, NPS {r.NpsDays}d, sample {r.SamplePct}%");
        }
        if (!b.Priorities.SequenceEqual(after.Priorities)) parts.Add("priorities: " + string.Join(" > ", after.Priorities));
        return parts.Count == 0 ? "no change in the numbers" : string.Join("; ", parts);
    }
}
