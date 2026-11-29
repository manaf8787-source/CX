using System.Text.Json;
using PsiCx.Domain;
using PsiCx.Rules;

namespace PsiCx.Application;

/// <summary>One line of the survey send log (spec 2.2): every candidate, sent or not, with the reason and the policy version used.</summary>
public sealed record SurveySendLogLine(
    string Id, string ContactId, string Product, string Instrument, string Moment, string EventId, string Kind,
    bool Sent, ContactReason Reason, int PolicyVersion, DateTimeOffset At, DateTimeOffset MomentAt, string? Channel = null);

public interface ISurveyContactStore
{
    Task<IReadOnlyList<SurveyInvitation>> InvitationsAsync(string contactId, CancellationToken ct = default);
    Task AddInvitationAsync(SurveyInvitation i, CancellationToken ct = default);
    Task AddLogAsync(SurveySendLogLine line, CancellationToken ct = default);
    Task<IReadOnlyList<SurveySendLogLine>> LogAsync(CancellationToken ct = default);
    /// <summary>False when this answer id was already stored (in-app answers are idempotent).</summary>
    Task<bool> TryAddAppAnswerAsync(string answerId, JsonElement raw, CancellationToken ct = default);
}

/// <summary>
/// The contact policy as the survey engines use it at send time (spec 2). PropX and the call survey ask it before sending and tell it
/// what went; every decision is logged.
/// </summary>
public interface IContactGate
{
    Task<ContactPolicy> PolicyAsync(CancellationToken ct = default);
    /// <summary>The decision for a candidate now. A refusal is logged; a "send" is not, until <see cref="RecordSentAsync"/>.</summary>
    Task<ContactDecision> CheckAsync(SurveyCandidate c, CancellationToken ct = default);
    Task RecordSentAsync(SurveyCandidate c, string? channel, CancellationToken ct = default);
    /// <summary>Logs a skip decided elsewhere (queue expired, suppressed, DNCR, no contact).</summary>
    Task LogSkipAsync(SurveyCandidate c, ContactReason reason, CancellationToken ct = default);
    /// <summary>Several candidates for one person due together: which one goes, which wait, which are dropped (spec 2.1).</summary>
    Task<CompeteResult> CompeteAsync(IReadOnlyList<(SurveyCandidate Candidate, DateTimeOffset DueAt)> due, CancellationToken ct = default);
}

public sealed record ContactPolicyView(ContactPolicy Policy, int Version, string? UpdatedBy, DateTimeOffset? UpdatedAt);
public sealed record ContactPolicyPreview(int Candidates, int Sent, IReadOnlyDictionary<ContactReason, int> Skipped);

public static class ContactPolicyJson
{
    private static readonly JsonSerializerOptions Json = PsiJson.Create();
    public static ContactPolicy? Read(JsonElement? v)
    {
        if (v is not { ValueKind: JsonValueKind.Object } e) return null;
        try { return e.Deserialize<ContactPolicy>(Json); } catch (JsonException) { return null; }
    }
    public static JsonElement Write(ContactPolicy p) => JsonSerializer.SerializeToElement(p, Json);
}

/// <summary>Validates the setting "contact_policy" (spec 1 ranges).</summary>
public sealed class ContactPolicyValidator : ISettingValidator
{
    public bool Handles(string key) => key == SettingKeys.ContactPolicy;
    public string? Validate(JsonElement value, JsonElement? previous)
    {
        var p = ContactPolicyJson.Read(value);
        if (p is null || p.Products is null || p.Priorities is null) return "The contact policy has every field of the policy.";
        var problems = ContactPolicyRules.Validate(p);
        return problems.Count == 0 ? null : string.Join(" ", problems);
    }
}

/// <summary>
/// Survey contact policy (Survey-Contact-Policy-Backend-Spec.md part A). The policy is the versioned setting "contact_policy", edited by
/// the Super admin and the Admin only (every save is a version and a ContactPolicyChanged audit line with the diff). Without a saved
/// version the defaults apply (version 0).
/// </summary>
public sealed class ContactPolicyService(ISettingsStore settings, SettingsService settingsService, ISurveyContactStore store, IClock clock) : IContactGate
{
    private static bool IsAdmin(Actor a) => a.Role is RoleId.Admin or RoleId.Useradmin;

    public async Task<ContactPolicyView> CurrentAsync(CancellationToken ct = default)
    {
        var v = await settings.CurrentAsync(SettingKeys.ContactPolicy, ct);
        var p = ContactPolicyJson.Read(v?.Value) ?? ContactPolicyRules.Default;
        return new ContactPolicyView(p, v?.Version ?? 0, v?.ByUserId, v?.At);
    }

    public async Task<ContactPolicy> PolicyAsync(CancellationToken ct = default) => (await CurrentAsync(ct)).Policy;

    /// <summary>Every signed-in role reads it (the CX side sees it read-only in the Surveys hub).</summary>
    public async Task<ServiceResult<ContactPolicyView>> GetAsync(Actor? actor, CancellationToken ct = default) =>
        actor is null ? ServiceResult<ContactPolicyView>.Fail(Failure.Unauthenticated, "Sign in first.") : ServiceResult<ContactPolicyView>.Ok(await CurrentAsync(ct));

    public async Task<ServiceResult<ContactPolicyView>> PutAsync(Actor? actor, ContactPolicy policy, int expectedVersion, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<ContactPolicyView>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!IsAdmin(actor)) return ServiceResult<ContactPolicyView>.Fail(Failure.Forbidden, "Only the Super admin and the Admin change the contact rules.");
        var r = await settingsService.PutAsync(actor, SettingKeys.ContactPolicy, ContactPolicyJson.Write(policy), expectedVersion, null, ct);
        if (!r.IsOk) return ServiceResult<ContactPolicyView>.Fail(r.Error!.Value, r.Message!);
        return ServiceResult<ContactPolicyView>.Ok(new ContactPolicyView(ContactPolicyJson.Read(r.Value!.Value)!, r.Value.Version, r.Value.ByUserId, r.Value.At));
    }

    public async Task<ServiceResult<IReadOnlyList<ContactPolicyView>>> VersionsAsync(Actor? actor, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<IReadOnlyList<ContactPolicyView>>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!IsAdmin(actor)) return ServiceResult<IReadOnlyList<ContactPolicyView>>.Fail(Failure.Forbidden, "The history is the Super admin's and the Admin's.");
        var all = await settings.HistoryAsync(SettingKeys.ContactPolicy, ct);
        return ServiceResult<IReadOnlyList<ContactPolicyView>>.Ok(all.OrderByDescending(v => v.Version)
            .Select(v => new ContactPolicyView(ContactPolicyJson.Read(v.Value) ?? ContactPolicyRules.Default, v.Version, v.ByUserId, v.At)).ToList());
    }

    /// <summary>Sends and skips, newest first. CX manager and the two admins.</summary>
    public async Task<ServiceResult<IReadOnlyList<SurveySendLogLine>>> SendLogAsync(Actor? actor, string? product, ContactReason? reason, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<IReadOnlyList<SurveySendLogLine>>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!(IsAdmin(actor) || actor.Role == RoleId.Cxmgr)) return ServiceResult<IReadOnlyList<SurveySendLogLine>>.Fail(Failure.Forbidden, "The send log is the CX manager's and the admins'.");
        var lines = (await store.LogAsync(ct)).Where(l =>
            (product is null || l.Product == product) && (reason is null || l.Reason == reason) && (from is null || l.At >= from) && (to is null || l.At <= to));
        return ServiceResult<IReadOnlyList<SurveySendLogLine>>.Ok(lines.OrderByDescending(l => l.At).Take(5000).ToList());
    }

    /// <summary>
    /// Applies a draft policy to the candidates of the last 30 days (in the order they came) and says how many would be sent or skipped by
    /// reason, so the admins see the effect of the numbers before saving. Skips that the policy does not decide (DNCR, suppression...) are left out.
    /// </summary>
    public async Task<ServiceResult<ContactPolicyPreview>> PreviewAsync(Actor? actor, ContactPolicy draft, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<ContactPolicyPreview>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!IsAdmin(actor)) return ServiceResult<ContactPolicyPreview>.Fail(Failure.Forbidden, "Only the Super admin and the Admin preview the contact rules.");
        var problems = ContactPolicyRules.Validate(draft);
        if (problems.Count > 0) return ServiceResult<ContactPolicyPreview>.Fail(Failure.Invalid, "The draft is not valid.", problems);
        var start = clock.UtcNow.AddDays(-30);
        var policyDecided = new HashSet<ContactReason> { ContactReason.Sent, ContactReason.SampledOut, ContactReason.GlobalCap, ContactReason.MinGap, ContactReason.ProductCap, ContactReason.BrandNpsCap, ContactReason.Duplicate };
        var lines = (await store.LogAsync(ct)).Where(l => l.At >= start && policyDecided.Contains(l.Reason)).OrderBy(l => l.At).ToList();
        var history = new Dictionary<string, List<SurveyInvitation>>();
        int sent = 0;
        var skipped = new Dictionary<ContactReason, int>();
        foreach (var l in lines)
        {
            if (!history.TryGetValue(l.ContactId, out var h))
                history[l.ContactId] = h = (await store.InvitationsAsync(l.ContactId, ct)).Where(i => i.SentAt < start).ToList();
            var c = new SurveyCandidate(l.ContactId, l.Product, l.Instrument, l.Moment, l.EventId, l.MomentAt, l.Kind);
            var d = ContactPolicyRules.Decide(draft, c, h, l.At);
            if (d.Send) { sent++; h.Add(new SurveyInvitation("sim", l.ContactId, l.Product, l.Instrument, l.Moment, l.Kind, l.EventId, l.At, null)); }
            else skipped[d.Reason] = skipped.GetValueOrDefault(d.Reason) + 1;
        }
        return ServiceResult<ContactPolicyPreview>.Ok(new ContactPolicyPreview(lines.Count, sent, skipped));
    }

    // ---- the gate (IContactGate) -----------------------------------------------------------------------------------------

    public async Task<ContactDecision> CheckAsync(SurveyCandidate c, CancellationToken ct = default)
    {
        var view = await CurrentAsync(ct);
        var d = ContactPolicyRules.Decide(view.Policy, c, await store.InvitationsAsync(c.ContactId, ct), clock.UtcNow);
        if (!d.Send) await Log(c, d.Reason, view.Version, null, ct);
        return d;
    }

    public async Task RecordSentAsync(SurveyCandidate c, string? channel, CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        await store.AddInvitationAsync(new SurveyInvitation($"inv-{Guid.NewGuid():N}"[..20], c.ContactId, c.Product, c.Instrument, c.Moment, c.Kind, c.EventId, now, channel), ct);
        await Log(c, ContactReason.Sent, (await CurrentAsync(ct)).Version, channel, ct);
    }

    public async Task LogSkipAsync(SurveyCandidate c, ContactReason reason, CancellationToken ct = default) =>
        await Log(c, reason, (await CurrentAsync(ct)).Version, null, ct);

    private Task Log(SurveyCandidate c, ContactReason reason, int version, string? channel, CancellationToken ct) =>
        store.AddLogAsync(new SurveySendLogLine($"ssl-{Guid.NewGuid():N}"[..20], c.ContactId, c.Product, c.Instrument, c.Moment, c.EventId, c.Kind,
            reason == ContactReason.Sent, reason, version, clock.UtcNow, c.MomentAt, channel), ct);

    /// <summary>
    /// Several candidates for one person due in the same run (spec 2.1), sorted by priority: the first that passes is the one to send.
    /// The others wait (a lost competition, or a cap that may clear) and are re-tried each run; once queueDays have passed since they were
    /// due they are dropped (queue_expired). A sampled-out or duplicate candidate is dropped at once. Refusals are logged once, when dropped.
    /// </summary>
    public async Task<CompeteResult> CompeteAsync(IReadOnlyList<(SurveyCandidate Candidate, DateTimeOffset DueAt)> due, CancellationToken ct = default)
    {
        var view = await CurrentAsync(ct);
        var p = view.Policy;
        var now = clock.UtcNow;
        SurveyCandidate? winner = null;
        var wait = new List<SurveyCandidate>();
        var dropped = new List<(SurveyCandidate, ContactReason)>();
        foreach (var (c, dueAt) in due.OrderBy(x => ContactPolicyRules.Rank(p, x.Candidate.Moment)).ThenBy(x => x.DueAt))
        {
            var d = ContactPolicyRules.Decide(p, c, await store.InvitationsAsync(c.ContactId, ct), now);
            if (winner is null && d.Send) { winner = c; continue; }
            if (!d.Send && d.Reason is ContactReason.SampledOut or ContactReason.Duplicate) { dropped.Add((c, d.Reason)); await Log(c, d.Reason, view.Version, null, ct); continue; }
            if (now - dueAt > TimeSpan.FromDays(p.QueueDays)) { dropped.Add((c, ContactReason.QueueExpired)); await Log(c, ContactReason.QueueExpired, view.Version, null, ct); }
            else wait.Add(c);
        }
        return new CompeteResult(winner, wait, dropped);
    }
}

public sealed record CompeteResult(SurveyCandidate? Send, IReadOnlyList<SurveyCandidate> Wait, IReadOnlyList<(SurveyCandidate Candidate, ContactReason Reason)> Dropped);
