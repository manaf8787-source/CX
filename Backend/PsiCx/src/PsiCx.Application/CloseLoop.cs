using System.Text.Json;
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
public sealed class CloseLoopService(ICloseLoopStore store, IRulesSource rules, ICloseLoopDncr dncr, AuditService audit, IClock clock,
    IUserStore? users = null, ISettingsStore? settings = null, ICloseLoopTimeline? timeline = null)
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

    /// <summary>
    /// 30 Nov (owner, 22 Nov): only the CX team member the row is given to records the call; the CX manager gives rows out and asks for
    /// another call, and does not call. An unassigned row is taken first ("Take it").
    /// </summary>
    private async Task<(CloseLoopItem? Item, ServiceResult<CloseLoopItem>? Fail)> LoadForCaller(Actor? actor, string id, CancellationToken ct)
    {
        var (i, fail) = await Load(actor, id, ct);
        if (fail is not null) return (null, fail);
        if (actor!.Role != RoleId.Cxteam) return (null, ServiceResult<CloseLoopItem>.Fail(Failure.Forbidden, "The CX team makes the calls; the CX manager gives them out."));
        if (i!.Assignment is null) return (null, ServiceResult<CloseLoopItem>.Fail(Failure.Forbidden, "Take this row first: nobody is given it yet."));
        if (i.Assignment.UserId != actor.UserId) return (null, ServiceResult<CloseLoopItem>.Fail(Failure.Forbidden, "This row is given to someone else; only they make the call."));
        return (i, null);
    }

    /// <summary>A call recorded clears the manager's "call again".</summary>
    private static CallAssignment? Called(CallAssignment? a) => a is { AskedAgain: true } ? a with { AskedAgain = false } : a;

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
        var (i, fail) = await LoadForCaller(actor, id, ct);
        if (fail is not null) return fail;
        if (await dncr.IsDncrAsync(i!.PersonId, ct)) return ServiceResult<CloseLoopItem>.Fail(Failure.Forbidden, "DNCR: no calls, no surveys by call.");
        if (string.IsNullOrWhiteSpace(reasonCode)) return ServiceResult<CloseLoopItem>.Fail(Failure.Invalid, "Give the reason code.");
        if (!Outcomes.Contains(outcome)) return ServiceResult<CloseLoopItem>.Fail(Failure.Invalid, "The outcome is reached, resolved on the call, declined or a callback.");
        if (resurveyOn is not null && !DateOnly.TryParse(resurveyOn, out _)) return ServiceResult<CloseLoopItem>.Fail(Failure.Invalid, "The re-survey date is a day.");
        var next = i with { ReasonCode = reasonCode, Outcome = outcome, Notes = notes?.Trim(), ResurveyOn = resurveyOn, Attempts = Math.Max(i.Attempts, 1), Status = CallStatus.Done, NextAttemptOn = null, Assignment = Called(i.Assignment) };
        var saved = await Save(i, next, actor!, new Bi($"Close the loop {i.Id}: interview recorded ({reasonCode}, {outcome})", $"إغلاق الحلقة {i.Id}: سُجّلت المقابلة ({reasonCode}، {outcome})"), ct);
        // 30 Nov: the interview sits on the person's timeline (KB section 7), written here and not by the browser
        if (saved.IsOk && timeline is not null)
            await timeline.AppendAsync(saved.Value!, $"i-ctl-{i.Id}-{saved.Value!.Rev}", $"close-the-loop-{i.Id}", "call", "outbound", "Close the loop interview",
                $"{CloseLoopLabels.Reason(reasonCode)} · {CloseLoopLabels.Outcome(outcome)}", null, actor!, ct);
        return saved;
    }

    /// <summary>No answer: attempts + 1 and the next working day; after the last try the row needs a human (still open).</summary>
    public async Task<ServiceResult<CloseLoopItem>> NoAnswerAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        var (i, fail) = await LoadForCaller(actor, id, ct);
        if (fail is not null) return fail;
        if (await dncr.IsDncrAsync(i!.PersonId, ct)) return ServiceResult<CloseLoopItem>.Fail(Failure.Forbidden, "DNCR: no calls, no surveys by call.");
        if (i.Status == CallStatus.Done) return ServiceResult<CloseLoopItem>.Fail(Failure.Conflict, "This call is already done.");
        var r = CallSchedule.RecordNoAnswer(new CallRow(i.Attempts, i.Channel), UaeTime.ToWall(clock.UtcNow), CallRules.FromBag(await rules.RulesAsync(ct)));
        var next = i with { Attempts = r.Attempts, Status = r.Status, NextAttemptOn = r.NextAttemptOn?.ToString("yyyy-MM-dd"), Assignment = Called(i.Assignment) };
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
        var saved = await Save(i, next, actor!, new Bi($"Close the loop {i.Id}: re-survey {i.FirstScore} → {secondScore}", $"إغلاق الحلقة {i.Id}: إعادة الاستبيان {i.FirstScore} ← {secondScore}"), ct);
        if (saved.IsOk && timeline is not null)
            await timeline.AppendAsync(saved.Value!, $"i-rs-{i.Id}-{saved.Value!.Rev}", $"re-survey-{i.Id}", "survey", "inbound", "Re-survey after resolution",
                $"{i.FirstScore} → {secondScore}", secondScore, actor!, ct);
        return saved;
    }

    // --- 30 Nov: who calls whom ------------------------------------------------------------------------------------------------

    private static bool Open(CloseLoopItem i) => i.Status != CallStatus.Done && i.Outcome is null;

    /// <summary>Who is on leave today, from the setting cx_away (none when it was never saved).</summary>
    public async Task<IReadOnlyDictionary<string, AwayPeriod>> AwayAsync(CancellationToken ct = default)
    {
        var v = settings is null ? null : await settings.CurrentAsync(SettingKeys.CxAway, ct);
        if (v is null) return new Dictionary<string, AwayPeriod>();
        try { return v.Value.Deserialize<Dictionary<string, AwayPeriod>>(PsiJson.Create()) ?? []; }
        catch (JsonException) { return new Dictionary<string, AwayPeriod>(); }
    }

    public static bool IsAwayOn(AwayPeriod? p, DateOnly day) =>
        p is not null && DateOnly.TryParse(p.From, out var f) && f <= day && (p.To is null || (DateOnly.TryParse(p.To, out var t) && t >= day));

    /// <summary>Why a person cannot take a row: not a CX team member, not active (left), or on leave today. Null when they can.</summary>
    private async Task<string?> CannotTake(string userId, CancellationToken ct)
    {
        if (users is null) return null;
        var u = await users.GetAsync(userId, ct);
        if (u is null) return "No such person in the directory.";
        if (u.RoleId != RoleId.Cxteam) return "Rows go to CX team members.";
        if (u.Status != UserStatus.Active) return $"{u.Name} is not active.";
        var today = DateOnly.FromDateTime(UaeTime.ToWall(clock.UtcNow));
        if (IsAwayOn((await AwayAsync(ct)).GetValueOrDefault(userId), today)) return $"{u.Name} is on leave today.";
        return null;
    }

    private async Task<string> NameOf(string? userId, CancellationToken ct) =>
        userId is null ? "" : users is null ? userId : (await users.GetAsync(userId, ct))?.Name ?? userId;

    /// <summary>
    /// The CX manager gives an open row to an active CX team member who is not on leave (or moves it from someone else); a CX team member
    /// takes an unassigned row for themselves. Giving it to the person who already holds it changes nothing.
    /// </summary>
    public async Task<ServiceResult<CloseLoopItem>> AssignAsync(Actor? actor, string id, string userId, string? note, CancellationToken ct = default)
    {
        var (i, fail) = await Load(actor, id, ct);
        if (fail is not null) return fail;
        if (!Open(i!)) return ServiceResult<CloseLoopItem>.Fail(Failure.Conflict, "This call is already done.");
        if (string.IsNullOrWhiteSpace(userId)) return ServiceResult<CloseLoopItem>.Fail(Failure.Invalid, "Say who calls.");
        if (actor!.Role == RoleId.Cxteam)
        {
            if (userId != actor.UserId) return ServiceResult<CloseLoopItem>.Fail(Failure.Forbidden, "The CX manager gives rows to others; you can take one for yourself.");
            if (i!.Assignment is not null) return ServiceResult<CloseLoopItem>.Fail(Failure.Conflict, i.Assignment.UserId == actor.UserId ? "It is already yours." : "Someone else has this row.");
        }
        if (i!.Assignment?.UserId == userId) return ServiceResult<CloseLoopItem>.Ok(i);
        if (await CannotTake(userId, ct) is { } why) return ServiceResult<CloseLoopItem>.Fail(Failure.Invalid, why);
        var name = await NameOf(userId, ct);
        var next = i with { Assignment = new CallAssignment(userId, clock.UtcNow, actor.UserId, false, string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            i.Assignment?.UserId, i.Assignment is null ? null : "manual") };
        var line = actor.UserId == userId
            ? new Bi($"Close the loop {i.Id}: taken by {name}", $"إغلاق الحلقة {i.Id}: استلمها {name}")
            : new Bi($"Close the loop {i.Id}: given to {name} to call", $"إغلاق الحلقة {i.Id}: أُسندت إلى {name} للاتصال");
        return await Save(i, next, actor, line, ct);
    }

    /// <summary>The CX manager takes an open row back to the pool.</summary>
    public async Task<ServiceResult<CloseLoopItem>> UnassignAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        var (i, fail) = await Load(actor, id, ct);
        if (fail is not null) return fail;
        if (actor!.Role != RoleId.Cxmgr) return ServiceResult<CloseLoopItem>.Fail(Failure.Forbidden, "The CX manager takes rows back.");
        if (!Open(i!)) return ServiceResult<CloseLoopItem>.Fail(Failure.Conflict, "This call is already done.");
        if (i!.Assignment is null) return ServiceResult<CloseLoopItem>.Ok(i);
        var name = await NameOf(i.Assignment.UserId, ct);
        return await Save(i, i with { Assignment = null }, actor, new Bi($"Close the loop {i.Id}: taken off {name}", $"إغلاق الحلقة {i.Id}: سُحبت من {name}"), ct);
    }

    /// <summary>The CX manager asks the person who holds a row with no answer to call again; it clears at their next attempt.</summary>
    public async Task<ServiceResult<CloseLoopItem>> AskAgainAsync(Actor? actor, string id, string? note, CancellationToken ct = default)
    {
        var (i, fail) = await Load(actor, id, ct);
        if (fail is not null) return fail;
        if (actor!.Role != RoleId.Cxmgr) return ServiceResult<CloseLoopItem>.Fail(Failure.Forbidden, "The CX manager asks for another call.");
        if (!Open(i!)) return ServiceResult<CloseLoopItem>.Fail(Failure.Conflict, "This call is already done.");
        if (i!.Assignment is null) return ServiceResult<CloseLoopItem>.Fail(Failure.Invalid, "Give the row to someone first.");
        if (i.Status is not (CallStatus.NoAnswer or CallStatus.NeedsHuman)) return ServiceResult<CloseLoopItem>.Fail(Failure.Invalid, "Ask again after a call with no answer.");
        if (i.Assignment.AskedAgain) return ServiceResult<CloseLoopItem>.Ok(i);
        var name = await NameOf(i.Assignment.UserId, ct);
        var next = i with { Assignment = i.Assignment with { AskedAgain = true, Note = string.IsNullOrWhiteSpace(note) ? i.Assignment.Note : note.Trim() } };
        return await Save(i, next, actor, new Bi($"Close the loop {i.Id}: asked {name} to call again", $"إغلاق الحلقة {i.Id}: طُلب من {name} الاتصال مرة أخرى"), ct);
    }

    public sealed record MoveResult(int Moved, IReadOnlyList<CloseLoopItem> Rows);

    /// <summary>
    /// The CX manager moves open rows to others, round robin ("Move to…" for someone on leave or who left). Each row remembers who held it
    /// and why. Every receiver must be able to take rows; nothing moves otherwise.
    /// </summary>
    public async Task<ServiceResult<MoveResult>> MoveAsync(Actor? actor, IReadOnlyList<string> itemIds, IReadOnlyList<string> toUserIds, string reason, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<MoveResult>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (actor.Role != RoleId.Cxmgr) return ServiceResult<MoveResult>.Fail(Failure.Forbidden, "The CX manager moves rows.");
        if (reason is not ("leave" or "left" or "manual")) return ServiceResult<MoveResult>.Fail(Failure.Invalid, "The reason is leave, left or manual.");
        var to = toUserIds.Where(u => !string.IsNullOrWhiteSpace(u)).Distinct().ToList();
        var ids = itemIds.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        if (ids.Count == 0 || to.Count == 0) return ServiceResult<MoveResult>.Fail(Failure.Invalid, "Say which rows and to whom.");
        if (ids.Count > 500) return ServiceResult<MoveResult>.Fail(Failure.Invalid, "Move at most 500 rows at a time.");
        foreach (var u in to) if (await CannotTake(u, ct) is { } why) return ServiceResult<MoveResult>.Fail(Failure.Invalid, why);
        var rows = new List<CloseLoopItem>();
        foreach (var id in ids)
        {
            var i = await store.GetAsync(id, ct);
            if (i is null) return ServiceResult<MoveResult>.Fail(Failure.NotFound, $"No such call-list row: {id}.");
            if (!Open(i)) return ServiceResult<MoveResult>.Fail(Failure.Conflict, $"{id} is already done.");
            rows.Add(i);
        }
        var at = clock.UtcNow;
        var saved = new List<CloseLoopItem>();
        for (var k = 0; k < rows.Count; k++)
        {
            var i = rows[k];
            var next = i with { Assignment = new CallAssignment(to[k % to.Count], at, actor.UserId, i.Assignment?.AskedAgain ?? false, i.Assignment?.Note, i.Assignment?.UserId, reason), Rev = i.Rev + 1 };
            if (!await store.TryReplaceAsync(next, i.Rev, ct)) return ServiceResult<MoveResult>.Fail(Failure.Conflict, $"Someone changed {i.Id} first; {saved.Count} moved. Reload and try again.");
            saved.Add(next);
        }
        var names = string.Join(", ", await Task.WhenAll(to.Select(u => NameOf(u, ct))));
        await audit.RecordAsync(actor, AuditKind.Action, new Bi($"Close the loop: moved {saved.Count} rows to {names} ({reason})", $"إغلاق الحلقة: نُقلت {saved.Count} حالة إلى {names} ({reason})"), Page, ct);
        return ServiceResult<MoveResult>.Ok(new MoveResult(saved.Count, saved));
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

/// <summary>
/// The calls to make, in My inbox. 30 Nov (owner): a CX team member sees only the rows given to them; a row given to nobody is the CX
/// manager's, who also gets one alert row "N calls are not given to anyone" (a new one each day while any is left, so the notification
/// comes back). Due or next attempt; "needs a human" and "asked you to call again" first.
/// </summary>
public sealed class CloseLoopInboxSource(ICloseLoopStore store) : IInboxSource
{
    public async Task<IReadOnlyList<InboxItem>> ItemsAsync(Actor actor, DateTimeOffset now, CancellationToken ct = default)
    {
        if (actor.Role is not (RoleId.Cxmgr or RoleId.Cxteam)) return [];
        var today = DateOnly.FromDateTime(UaeTime.ToWall(now));
        static int? Days(string? d, DateOnly today) => DateOnly.TryParse(d, out var x) ? x.DayNumber - today.DayNumber : null;
        var open = (await store.ListAsync(ct)).Where(i => i.Status != CallStatus.Done && i.Outcome is null && i.Channel == CallChannel.Human).ToList();
        var mine = actor.Role == RoleId.Cxteam
            ? open.Where(i => i.Assignment?.UserId == actor.UserId).ToList()
            : open.Where(i => i.Assignment is null).ToList();
        var rows = mine.Select(i =>
        {
            var human = i.Status == CallStatus.NeedsHuman;
            var left = Days(i.NextAttemptOn ?? i.DueOn, today);
            var again = i.Assignment is { AskedAgain: true };
            var text = actor.Role == RoleId.Cxmgr
                ? new Bi($"Close the loop: not given to anyone yet, give it to a CX team member (score {i.FirstScore}) · {i.Environment}", $"إغلاق الحلقة: غير مُسندة لأحد بعد، أسندها لموظف في فريق تجربة العملاء (التقييم {i.FirstScore}) · {i.Environment}")
                : again ? new Bi($"Close the loop: the CX manager asked you to call again (score {i.FirstScore}) · {i.Environment}", $"إغلاق الحلقة: طلب مدير تجربة العملاء أن تتصل مرة أخرى (التقييم {i.FirstScore}) · {i.Environment}")
                : human ? new Bi($"Close the loop: no answer after {i.Attempts} tries, reach them another way · {i.Environment}", $"إغلاق الحلقة: لا رد بعد {i.Attempts} محاولات، تواصل بطريقة أخرى · {i.Environment}")
                : new Bi($"Close the loop: call a detractor (score {i.FirstScore}) · {i.Environment}", $"إغلاق الحلقة: اتصل بعميل غير راضٍ (التقييم {i.FirstScore}) · {i.Environment}");
            return new InboxItem($"call:{i.Id}", InboxKind.Call, text, left, DayUnit.D, null, again || human || i.Severity == Severity.Critical ? 2 : 1,
                $"/close-the-loop?item={i.Id}", i.Severity == Severity.Critical);
        }).ToList();
        if (actor.Role == RoleId.Cxmgr && mine.Count > 0)
            rows.Insert(0, new InboxItem($"calls-unassigned:{today:yyyy-MM-dd}", InboxKind.Call,
                new Bi($"You have {mine.Count} close-the-loop call{(mine.Count == 1 ? "" : "s")} not given to anyone", $"لديك {mine.Count} من مكالمات إغلاق الحلقة غير مُسندة لأحد"),
                null, DayUnit.D, null, 2, "/close-the-loop", mine.Any(i => i.Severity == Severity.Critical)));
        return rows;
    }
}

/// <summary>The English words the timeline shows for an interview (REASON_CODE_LABEL and INTERVIEW_OUTCOME_LABEL in utils/closeTheLoop.ts).</summary>
public static class CloseLoopLabels
{
    private static readonly Dictionary<string, string> Reasons = new(StringComparer.Ordinal)
    {
        ["slow_or_no_reply"] = "Slow or no reply", ["promise_not_kept"] = "Promise not kept", ["wrong_information"] = "Wrong or missing information",
        ["attitude"] = "Attitude", ["paperwork_handoff"] = "Paperwork or hand-off", ["app_website"] = "App or website", ["price_payment"] = "Price or payment plan",
        ["nothing_suitable"] = "Nothing suitable", ["switched_channels"] = "Had to switch channels", ["other"] = "Other",
    };
    private static readonly Dictionary<string, string> Outcomes = new(StringComparer.Ordinal)
    {
        ["reached"] = "Reached", ["resolved_on_call"] = "Resolved on call", ["declined"] = "Declined — no retry", ["callback_requested"] = "Asked for a callback",
    };
    public static string Reason(string code) => Reasons.GetValueOrDefault(code, code);
    public static string Outcome(string code) => Outcomes.GetValueOrDefault(code, code);
}

/// <summary>30 Nov: writes a close-the-loop step (the interview, the re-survey answer) on the person's timeline.</summary>
public interface ICloseLoopTimeline
{
    Task AppendAsync(CloseLoopItem item, string id, string sourceRef, string channel, string direction, string reason, string outcome, int? score, Actor actor, CancellationToken ct = default);
}

/// <summary>
/// The timeline is still the collection "interactions" (no engine of its own yet): the line is added on the server, with the version
/// check (three tries when someone saved at the same moment), and the same id is never added twice. The person's language comes from the
/// collection "persons" (English when unknown). Same JSON as Interaction in React-Frontend/src/types/domain.ts.
/// </summary>
public sealed class CollectionCloseLoopTimeline(ICollectionStore collections, IClock clock) : ICloseLoopTimeline
{
    public const string Interactions = "interactions";

    public async Task AppendAsync(CloseLoopItem item, string id, string sourceRef, string channel, string direction, string reason, string outcome, int? score, Actor actor, CancellationToken ct = default)
    {
        var language = "en";
        var persons = await collections.GetAsync("persons", ct);
        if (persons?.Value is { ValueKind: JsonValueKind.Array } list)
            foreach (var p in list.EnumerateArray())
                if (p.TryGetProperty("id", out var pid) && pid.GetString() == item.PersonId && p.TryGetProperty("language", out var l) && l.GetString() is "ar")
                    language = "ar";
        var line = new System.Text.Json.Nodes.JsonObject
        {
            ["id"] = id, ["personKey"] = item.PersonId, ["sourceRef"] = sourceRef, ["channel"] = channel, ["direction"] = direction,
            ["occurredAt"] = clock.UtcNow.ToString("o"), ["product"] = JsonSerializer.SerializeToNode(item.Product, PsiJson.Create()),
            ["environment"] = item.Environment, ["envId"] = JsonSerializer.SerializeToNode(item.EnvId, PsiJson.Create()), ["language"] = language,
            ["reason"] = reason, ["outcome"] = outcome, ["problemFlags"] = new System.Text.Json.Nodes.JsonArray(),
        };
        if (score is { } sc) line["score"] = sc;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var doc = await collections.GetAsync(Interactions, ct);
            var rows = doc?.Value is { ValueKind: JsonValueKind.Array } v ? System.Text.Json.Nodes.JsonNode.Parse(v.GetRawText())!.AsArray() : [];
            if (rows.Any(r => r?["id"]?.GetValue<string>() == id)) return;
            rows.Add(line.DeepClone());
            var version = doc?.Version ?? 0;
            var next = new CollectionDoc(Interactions, JsonSerializer.SerializeToElement(rows), version + 1, clock.UtcNow, actor.UserId);
            if (await collections.TrySaveAsync(next, version, ct)) return;
        }
    }
}

/// <summary>30 Nov: the setting cx_away is an object of user id to { from, to?, byUserId? }; days are YYYY-MM-DD and the last day is not before the first.</summary>
public sealed class CxAwayValidator : ISettingValidator
{
    public bool Handles(string key) => key == SettingKeys.CxAway;

    public string? Validate(JsonElement value, JsonElement? previous)
    {
        if (value.ValueKind != JsonValueKind.Object) return "Leave is kept per person: an object of user id to a period.";
        foreach (var p in value.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(p.Name)) return "Every period belongs to a person.";
            if (p.Value.ValueKind != JsonValueKind.Object) return $"The leave of {p.Name} is a period.";
            if (!p.Value.TryGetProperty("from", out var f) || f.ValueKind != JsonValueKind.String || !DateOnly.TryParse(f.GetString(), out var from))
                return $"The leave of {p.Name} needs a first day.";
            if (p.Value.TryGetProperty("to", out var t) && t.ValueKind != JsonValueKind.Null)
            {
                if (t.ValueKind != JsonValueKind.String || !DateOnly.TryParse(t.GetString(), out var to)) return $"The last day of {p.Name}'s leave is a day.";
                if (to < from) return $"The leave of {p.Name} ends before it starts.";
            }
        }
        return null;
    }
}
