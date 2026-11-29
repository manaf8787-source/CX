using PsiCx.Domain;
using PsiCx.Rules;
using PsiCx.Rules.Access;

namespace PsiCx.Application;

public interface ICloseLoopStore
{
    Task<IReadOnlyList<CloseLoopItem>> ListAsync(CancellationToken ct = default);
    Task<CloseLoopItem?> GetAsync(string id, CancellationToken ct = default);
    Task<bool> TryReplaceAsync(CloseLoopItem next, int expectedRev, CancellationToken ct = default);
    Task<int> ImportAsync(IReadOnlyList<CloseLoopItem> items, CancellationToken ct = default);
}

/// <summary>Whether a person is on the do-not-call register; until the person directory is on the server, nobody is known to be. [Proposed]</summary>
public interface ICloseLoopDncr
{
    Task<bool> IsDncrAsync(string personId, CancellationToken ct = default);
}

public sealed class NoCloseLoopDncr : ICloseLoopDncr
{
    public Task<bool> IsDncrAsync(string personId, CancellationToken ct = default) => Task.FromResult(false);
}

public sealed record RecoveryResult(string Status, string Reason, string? Provisional, int? Delta, DateTimeOffset? WindowEndsAt);

/// <summary>Port of utils/closeTheLoop.ts recoveryStatus: the 60-day window from the incident; the last decisive event in it decides.</summary>
public static class Recovery
{
    public const int WindowDays = 60;
    public static bool IsRecoveryRating(string instrument, int score) => instrument == "nps" ? score >= 7 : score >= 4;
    public static bool IsDetractorRating(string instrument, int score) => instrument == "nps" ? score <= 6 : score <= 2;

    private static (bool Positive, string Reason)? Decisive(RecoveryEvent e, string fallback) => e.Kind switch
    {
        "rating" when e.Score is { } s => IsRecoveryRating(e.Instrument ?? fallback, s) ? (true, (e.Instrument ?? fallback) == "nps" ? "promoter_or_passive" : "good_rating")
            : IsDetractorRating(e.Instrument ?? fallback, s) ? (false, "detractor_rating") : null,
        "transaction" => (true, "transaction"),
        "renewal" => (true, "renewal"),
        "new_lead" => (true, "new_lead"),
        "contact" => e.Complaint == true ? null : (true, "clean_contact"),
        "cancel" => (false, "cancelled"),
        _ => null,
    };

    public static RecoveryResult Status(CloseLoopItem item, DateTimeOffset now)
    {
        var instrument = item.Instrument ?? "nps";
        int? delta = item.SecondScore is { } s2 ? s2 - item.FirstScore : null;
        if (item.IncidentAt is not { } start) return new RecoveryResult("too_early", "window_open", null, delta, null);
        var end = start.AddDays(WindowDays);
        var timed = (item.FollowUps ?? []).Select(e => (e.At, D: Decisive(e, instrument))).ToList();
        if (item.SecondScore is { } sc && item.ResurveyedAt is { } ra) timed.Add((ra, Decisive(new RecoveryEvent(ra, "rating", instrument, sc), instrument)));
        (bool Positive, string Reason)? last = null;
        foreach (var x in timed.Where(x => x.At > start && x.At <= end && x.At <= now).OrderBy(x => x.At)) if (x.D is not null) last = x.D;
        if (now < end) return new RecoveryResult("too_early", "window_open", last is null ? null : last.Value.Positive ? "recovered" : "not_recovered", delta, end);
        if (last is { } l) return new RecoveryResult(l.Positive ? "recovered" : "not_recovered", l.Reason, null, delta, end);
        return new RecoveryResult("not_recovered", timed.Any(x => x.At > start && x.At <= end) ? "nothing_decisive" : "silent", null, delta, end);
    }
}

/// <summary>
/// The close-the-loop call list on the server (29 Nov). The CX team records the interview (reason code, outcome, notes, re-survey date),
/// a "no answer" (attempts, the next working day, "needs a human" after the last try: CallSchedule), and the re-survey score (recovered
/// when it is a recovery rating inside the 60-day window). Every step is in the audit log. [Proposed] who writes: the CX manager and team.
/// </summary>
public sealed class CloseLoopService(ICloseLoopStore store, IRulesSource rules, ICloseLoopDncr dncr, AuditService audit, IClock clock)
{
    public const string Page = "/close-the-loop";
    private const string Collection = "detractor-call-items";
    private static bool Writes(Actor a) => a.Role is RoleId.Cxmgr or RoleId.Cxteam;

    public async Task<ServiceResult<IReadOnlyList<CloseLoopItem>>> ListAsync(Actor? actor, EnvId? env, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<IReadOnlyList<CloseLoopItem>>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!CollectionAccess.CanRead(Collection, actor.Role)) return ServiceResult<IReadOnlyList<CloseLoopItem>>.Fail(Failure.Forbidden, "The call list is not open to this role.");
        var scope = EnvAccess.Effective(actor, env);
        if (!scope.IsOk) return ServiceResult<IReadOnlyList<CloseLoopItem>>.Fail(scope.Error!.Value, scope.Message!);
        return ServiceResult<IReadOnlyList<CloseLoopItem>>.Ok((await store.ListAsync(ct)).Where(i => scope.Value.Includes(i.EnvId)).ToList());
    }

    private async Task<(CloseLoopItem? Item, ServiceResult<CloseLoopItem>? Fail)> Load(Actor? actor, string id, CancellationToken ct)
    {
        if (actor is null) return (null, ServiceResult<CloseLoopItem>.Fail(Failure.Unauthenticated, "Sign in first."));
        if (!Writes(actor)) return (null, ServiceResult<CloseLoopItem>.Fail(Failure.Forbidden, "The CX manager and the CX team work the call list."));
        var i = await store.GetAsync(id, ct);
        return i is null ? (null, ServiceResult<CloseLoopItem>.Fail(Failure.NotFound, "No such call-list row.")) : (i, null);
    }

    private async Task<ServiceResult<CloseLoopItem>> Save(CloseLoopItem before, CloseLoopItem next, Actor a, Bi line, CancellationToken ct)
    {
        next = next with { Rev = before.Rev + 1 };
        if (!await store.TryReplaceAsync(next, before.Rev, ct)) return ServiceResult<CloseLoopItem>.Fail(Failure.Conflict, "Someone changed this row first. Reload and try again.");
        await audit.RecordAsync(a, AuditKind.Action, line, Page, ct);
        return ServiceResult<CloseLoopItem>.Ok(next);
    }

    private static readonly HashSet<string> Outcomes = ["reached", "resolved_on_call", "declined", "callback_requested"];

    /// <summary>The interview is the call: the row is done. A re-survey date is 7 to 14 days ahead when given.</summary>
    public async Task<ServiceResult<CloseLoopItem>> InterviewAsync(Actor? actor, string id, string reasonCode, string outcome, string? notes, string? resurveyOn, CancellationToken ct = default)
    {
        var (i, fail) = await Load(actor, id, ct);
        if (fail is not null) return fail;
        if (await dncr.IsDncrAsync(i!.PersonId, ct)) return ServiceResult<CloseLoopItem>.Fail(Failure.Forbidden, "DNCR: no calls, no surveys by call.");
        if (string.IsNullOrWhiteSpace(reasonCode)) return ServiceResult<CloseLoopItem>.Fail(Failure.Invalid, "Give the reason code.");
        if (!Outcomes.Contains(outcome)) return ServiceResult<CloseLoopItem>.Fail(Failure.Invalid, "The outcome is reached, resolved on the call, declined or a callback.");
        if (resurveyOn is not null && !DateOnly.TryParse(resurveyOn, out _)) return ServiceResult<CloseLoopItem>.Fail(Failure.Invalid, "The re-survey date is a day.");
        var next = i with { ReasonCode = reasonCode, Outcome = outcome, Notes = notes?.Trim(), ResurveyOn = resurveyOn, Attempts = Math.Max(i.Attempts, 1), Status = CallStatus.Done, NextAttemptOn = null };
        return await Save(i, next, actor!, new Bi($"Close the loop {i.Id}: interview recorded ({reasonCode}, {outcome})", $"إغلاق الحلقة {i.Id}: سُجّلت المقابلة ({reasonCode}، {outcome})"), ct);
    }

    /// <summary>No answer: attempts + 1 and the next working day; after the last try the row needs a human (still open).</summary>
    public async Task<ServiceResult<CloseLoopItem>> NoAnswerAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        var (i, fail) = await Load(actor, id, ct);
        if (fail is not null) return fail;
        if (await dncr.IsDncrAsync(i!.PersonId, ct)) return ServiceResult<CloseLoopItem>.Fail(Failure.Forbidden, "DNCR: no calls, no surveys by call.");
        if (i.Status == CallStatus.Done) return ServiceResult<CloseLoopItem>.Fail(Failure.Conflict, "This call is already done.");
        var r = CallSchedule.RecordNoAnswer(new CallRow(i.Attempts, i.Channel), UaeTime.ToWall(clock.UtcNow), CallRules.FromBag(await rules.RulesAsync(ct)));
        var next = i with { Attempts = r.Attempts, Status = r.Status, NextAttemptOn = r.NextAttemptOn?.ToString("yyyy-MM-dd") };
        return await Save(i, next, actor!, new Bi($"Close the loop {i.Id}: no answer (attempt {r.Attempts})", $"إغلاق الحلقة {i.Id}: لا رد (المحاولة {r.Attempts})"), ct);
    }

    /// <summary>The 7–14 day re-survey score. RecoveredAt is set at the first recovery inside the window.</summary>
    public async Task<ServiceResult<CloseLoopItem>> ResurveyAsync(Actor? actor, string id, int secondScore, CancellationToken ct = default)
    {
        var (i, fail) = await Load(actor, id, ct);
        if (fail is not null) return fail;
        var ins = i!.Instrument ?? "nps";
        var (min, max) = ins == "nps" ? (0, 10) : (1, 5);
        if (secondScore < min || secondScore > max) return ServiceResult<CloseLoopItem>.Fail(Failure.Invalid, $"The score is {min} to {max}.");
        var now = clock.UtcNow;
        var next = i with { SecondScore = secondScore, ResurveyedAt = now };
        var st = Recovery.Status(next, now);
        if (next.RecoveredAt is null && (st.Status == "recovered" || st.Provisional == "recovered")) next = next with { RecoveredAt = now };
        return await Save(i, next, actor!, new Bi($"Close the loop {i.Id}: re-survey {i.FirstScore} → {secondScore}", $"إغلاق الحلقة {i.Id}: إعادة الاستبيان {i.FirstScore} ← {secondScore}"), ct);
    }

    public async Task<ServiceResult<int>> ImportAsync(Actor? actor, IReadOnlyList<CloseLoopItem> items, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<int>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (actor.Role != RoleId.Cxmgr) return ServiceResult<int>.Fail(Failure.Forbidden, "The CX manager moves the call list.");
        if ((await store.ListAsync(ct)).Count > 0) return ServiceResult<int>.Fail(Failure.Conflict, "The call list is already on the server.");
        if (items.Select(i => i.Id).Distinct().Count() != items.Count || items.Any(i => string.IsNullOrWhiteSpace(i.Id))) return ServiceResult<int>.Fail(Failure.Invalid, "Every row needs its own id.");
        return ServiceResult<int>.Ok(await store.ImportAsync(items.Select(i => i with { Rev = 0 }).ToList(), ct));
    }
}

/// <summary>29 Nov: the calls to make, in My inbox (the CX team and the CX manager): due or next attempt; "needs a human" first.</summary>
public sealed class CloseLoopInboxSource(ICloseLoopStore store) : IInboxSource
{
    public async Task<IReadOnlyList<InboxItem>> ItemsAsync(Actor actor, DateTimeOffset now, CancellationToken ct = default)
    {
        if (actor.Role is not (RoleId.Cxmgr or RoleId.Cxteam)) return [];
        var today = DateOnly.FromDateTime(UaeTime.ToWall(now));
        static int? Days(string? d, DateOnly today) => DateOnly.TryParse(d, out var x) ? x.DayNumber - today.DayNumber : null;
        return (await store.ListAsync(ct)).Where(i => i.Status != CallStatus.Done && i.Channel == CallChannel.Human).Select(i =>
        {
            var human = i.Status == CallStatus.NeedsHuman;
            var left = Days(i.NextAttemptOn ?? i.DueOn, today);
            return new InboxItem($"call:{i.Id}", InboxKind.Call,
                human ? new Bi($"Close the loop: no answer after {i.Attempts} tries, reach them another way · {i.Environment}", $"إغلاق الحلقة: لا رد بعد {i.Attempts} محاولات، تواصل بطريقة أخرى · {i.Environment}")
                      : new Bi($"Close the loop: call a detractor (score {i.FirstScore}) · {i.Environment}", $"إغلاق الحلقة: اتصل بعميل غير راضٍ (التقييم {i.FirstScore}) · {i.Environment}"),
                left, DayUnit.D, null, human || i.Severity == Severity.Critical ? 2 : 1, "/close-the-loop", i.Severity == Severity.Critical);
        }).ToList();
    }
}
