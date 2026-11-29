using System.Security.Cryptography;
using System.Text.Json;
using PsiCx.Domain;
using PsiCx.Rules;

namespace PsiCx.Application;

public sealed record MsDistribute(string ChecklistId, string? ScenarioId, string ShopperId, DateTimeOffset DueAt, MsDelivery Delivery);

/// <summary>The task and, for the link modes only, the token: shown once to whoever sends the message, stored as a hash.</summary>
public sealed record MsDistributed(MsAssignment Assignment, string? Token);

/// <summary>What a shopper sees of an answer: no score, no weight, no critical flag, no "fails".</summary>
public sealed record MsTaskOption(string Id, string LabelEn, string LabelAr);
public sealed record MsTaskQuestion(string Id, int Position, string TextEn, string TextAr, MsQuestionType Type, IReadOnlyList<MsTaskOption>? Options, bool Required, MsShowIf? ShowIf, IReadOnlyList<MsAccept>? Accept);
public sealed record MsTaskScenario(string TitleEn, string TitleAr);
public sealed record MsTaskView(
    string AssignmentId, string NameEn, string NameAr, MsChannel Channel, MsTaskScenario? Scenario, DateTimeOffset DueAt, MsAssignmentStatus Status,
    IReadOnlyList<MsTaskQuestion> Questions, IReadOnlyDictionary<string, JsonElement> Answers);

public sealed record MsSubmitResult(int? Score, bool CriticalFailure, string Severity);

/// <summary>A task as the CX side reads it: the version it was sent with, the stored answers and the score recomputed from them.</summary>
public sealed record MsAssignmentDetail(MsAssignment Assignment, MsChecklist Checklist, IReadOnlyDictionary<string, JsonElement> Answers, MsScoreResult Result, IReadOnlyList<string> Missing);

/// <summary>
/// Delivery to the shopper and the shopper's side of a task (29 Nov): the five delivery modes, the token page, My tasks, saving as they go, and the submit that recomputes the score on the server.
/// The WhatsApp Flow generation, the Meta templates and the message senders are separate pieces; this service only creates the task and its token.
/// </summary>
public sealed class MsAssignmentService(IMsAssignmentStore store, IMsChecklistStore checklists, IMsScenarioStore scenarios, IUserStore users, MsAccessGate gate, AuditService audit, IClock clock)
{
    public static readonly TimeSpan TokenGrace = TimeSpan.FromDays(2);

    private static ServiceResult<T> Fail<T>(Failure f, string m) => ServiceResult<T>.Fail(f, m);
    private static bool IsLink(MsDelivery d) => d is MsDelivery.WaLink or MsDelivery.SmsLink or MsDelivery.EmailLink;

    private static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    /// <summary>The delivery modes this checklist can use. A checklist that allows audio cannot go through a WhatsApp Flow, so the page falls back to the link.</summary>
    public static IReadOnlyList<MsDelivery> Available(MsChecklist c) =>
        Enum.GetValues<MsDelivery>().Where(d => d != MsDelivery.WaFlow || MsDynamic.FlowCompatible(c.Questions)).ToList();

    public async Task<ServiceResult<MsDistributed>> DistributeAsync(Actor? actor, MsDistribute d, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return Fail<MsDistributed>(g.Error!.Value, g.Message!);
        var c = await checklists.GetAsync(d.ChecklistId, ct);
        if (c is null) return Fail<MsDistributed>(Failure.NotFound, "No such checklist.");
        if (c.Status != MsStatus.Published) return Fail<MsDistributed>(Failure.Conflict, "Only a published checklist is sent to a shopper.");
        if (!Available(c).Contains(d.Delivery)) return Fail<MsDistributed>(Failure.Invalid, "This checklist allows audio, which a WhatsApp Flow cannot show. Use the WhatsApp link instead.");
        if (d.ScenarioId is { } sid)
        {
            var s = await scenarios.GetAsync(sid, ct);
            if (s is null || s.Status != MsStatus.Published) return Fail<MsDistributed>(Failure.Invalid, "The scenario must be a published one.");
        }
        var shopper = await users.GetAsync(d.ShopperId, ct);
        if (shopper is null || shopper.RoleId != RoleId.Shopper || shopper.Status != UserStatus.Active) return Fail<MsDistributed>(Failure.Invalid, "The task goes to an active shopper.");
        var now = clock.UtcNow;
        if (d.DueAt <= now) return Fail<MsDistributed>(Failure.Invalid, "The due date is in the past.");
        string? token = IsLink(d.Delivery) ? NewToken() : null;
        var a = new MsAssignment("ms-" + Guid.NewGuid().ToString("N")[..12], c.Id, d.ScenarioId, shopper.Id, d.DueAt, d.Delivery,
            token is null ? null : InviteToken.Hash(token), token is null ? null : d.DueAt + TokenGrace, MsAssignmentStatus.Sent, now, actor!.UserId, null, null, false, null, null);
        await store.AddAsync(a, ct);
        await audit.RecordAsync(actor, AuditKind.Action, new Bi($"Sent a Mystery shopper task ({d.Delivery.ToString().ToLowerInvariant()}) from '{(c.NameEn.Length > 0 ? c.NameEn : c.NameAr)}' version {c.Version}", $"أرسل مهمة متسوق سري من '{(c.NameEn.Length > 0 ? c.NameEn : c.NameAr)}' الإصدار {c.Version}"), MsChecklistService.Path, ct);
        return ServiceResult<MsDistributed>.Ok(new MsDistributed(a, token));
    }

    public async Task<ServiceResult<IReadOnlyList<MsAssignment>>> ListAsync(Actor? actor, MsAssignmentStatus? status, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return Fail<IReadOnlyList<MsAssignment>>(g.Error!.Value, g.Message!);
        return ServiceResult<IReadOnlyList<MsAssignment>>.Ok((await store.ListAsync(ct)).Where(a => status is null || a.Status == status).OrderByDescending(a => a.CreatedAt).ToList());
    }

    public async Task<ServiceResult<MsAssignmentDetail>> DetailAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return Fail<MsAssignmentDetail>(g.Error!.Value, g.Message!);
        var a = await store.GetAsync(id, ct);
        if (a is null) return Fail<MsAssignmentDetail>(Failure.NotFound, "No such task.");
        var c = (await checklists.GetAsync(a.ChecklistId, ct))!;
        var answers = await AnswerMapAsync(a.Id, ct);
        var eff = MsDynamic.Effective(c.Questions, answers);
        return ServiceResult<MsAssignmentDetail>.Ok(new MsAssignmentDetail(a, c, eff, MsDynamic.Score(c.Questions, eff), MsDynamic.Missing(c.Questions, eff)));
    }

    private async Task<Dictionary<string, JsonElement>> AnswerMapAsync(string assignmentId, CancellationToken ct) =>
        (await store.AnswersAsync(assignmentId, ct)).ToDictionary(x => x.QuestionId, x => x.Value);

    // ---- the shopper's side ----

    /// <summary>My tasks: only the signed-in shopper's own, whatever the delivery mode.</summary>
    public async Task<ServiceResult<IReadOnlyList<MsAssignment>>> MineAsync(Actor? actor, CancellationToken ct = default)
    {
        if (actor is null) return Fail<IReadOnlyList<MsAssignment>>(Failure.Unauthenticated, "Sign in first.");
        if (actor.Role != RoleId.Shopper) return Fail<IReadOnlyList<MsAssignment>>(Failure.Forbidden, "My tasks are for shoppers.");
        return ServiceResult<IReadOnlyList<MsAssignment>>.Ok((await store.ListAsync(ct)).Where(a => a.ShopperId == actor.UserId).OrderBy(a => a.DueAt).ToList());
    }

    private async Task<ServiceResult<MsAssignment>> ByTokenAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return Fail<MsAssignment>(Failure.NotFound, "This link is not valid.");
        var a = await store.GetByTokenHashAsync(InviteToken.Hash(token.Trim()), ct);
        if (a is null || a.Status == MsAssignmentStatus.Submitted) return Fail<MsAssignment>(Failure.NotFound, "This link is not valid.");
        if (a.TokenExpiresAt is { } exp && clock.UtcNow > exp) return Fail<MsAssignment>(Failure.NotFound, "This link has expired.");
        return ServiceResult<MsAssignment>.Ok(a);
    }

    private async Task<ServiceResult<MsAssignment>> OwnAsync(Actor? actor, string id, CancellationToken ct)
    {
        if (actor is null) return Fail<MsAssignment>(Failure.Unauthenticated, "Sign in first.");
        if (actor.Role != RoleId.Shopper) return Fail<MsAssignment>(Failure.Forbidden, "Tasks are for shoppers.");
        var a = await store.GetAsync(id, ct);
        // a task of another shopper looks like a task that does not exist
        return a is null || a.ShopperId != actor.UserId ? Fail<MsAssignment>(Failure.NotFound, "No such task.") : ServiceResult<MsAssignment>.Ok(a);
    }

    private async Task<MsTaskView> ViewAsync(MsAssignment a, CancellationToken ct)
    {
        var c = (await checklists.GetAsync(a.ChecklistId, ct))!;
        var sc = a.ScenarioId is { } sid ? await scenarios.GetAsync(sid, ct) : null;
        var qs = c.Questions.OrderBy(q => q.Position).Select(q => new MsTaskQuestion(q.Id!, q.Position, q.TextEn ?? "", q.TextAr ?? "", q.Type,
            q.Options?.Select(o => new MsTaskOption(o.Id, o.LabelEn ?? "", o.LabelAr ?? "")).ToList(), q.Required, q.ShowIf, q.Accept)).ToList();
        var answers = MsDynamic.Effective(c.Questions, await AnswerMapAsync(a.Id, ct));
        return new MsTaskView(a.Id, c.NameEn, c.NameAr, c.Channel, sc is null ? null : new MsTaskScenario(sc.TitleEn, sc.TitleAr), a.DueAt, a.Status, qs, answers);
    }

    public async Task<ServiceResult<MsTaskView>> OpenByTokenAsync(string token, CancellationToken ct = default)
    {
        var a = await ByTokenAsync(token, ct);
        return a.IsOk ? ServiceResult<MsTaskView>.Ok(await ViewAsync(a.Value!, ct)) : Fail<MsTaskView>(a.Error!.Value, a.Message!);
    }

    public async Task<ServiceResult<MsTaskView>> OpenMineAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        var a = await OwnAsync(actor, id, ct);
        return a.IsOk ? ServiceResult<MsTaskView>.Ok(await ViewAsync(a.Value!, ct)) : Fail<MsTaskView>(a.Error!.Value, a.Message!);
    }

    public async Task<ServiceResult<MsTaskView>> SaveByTokenAsync(string token, IReadOnlyDictionary<string, JsonElement> answers, CancellationToken ct = default)
    {
        var a = await ByTokenAsync(token, ct);
        return a.IsOk ? await SaveCoreAsync(a.Value!, answers, ct) : Fail<MsTaskView>(a.Error!.Value, a.Message!);
    }

    public async Task<ServiceResult<MsTaskView>> SaveMineAsync(Actor? actor, string id, IReadOnlyDictionary<string, JsonElement> answers, CancellationToken ct = default)
    {
        var a = await OwnAsync(actor, id, ct);
        return a.IsOk ? await SaveCoreAsync(a.Value!, answers, ct) : Fail<MsTaskView>(a.Error!.Value, a.Message!);
    }

    public async Task<ServiceResult<MsSubmitResult>> SubmitByTokenAsync(string token, CancellationToken ct = default)
    {
        var a = await ByTokenAsync(token, ct);
        return a.IsOk ? await SubmitCoreAsync(a.Value!, ct) : Fail<MsSubmitResult>(a.Error!.Value, a.Message!);
    }

    public async Task<ServiceResult<MsSubmitResult>> SubmitMineAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        var a = await OwnAsync(actor, id, ct);
        return a.IsOk ? await SubmitCoreAsync(a.Value!, ct) : Fail<MsSubmitResult>(a.Error!.Value, a.Message!);
    }

    /// <summary>
    /// Answers save as the shopper goes: what is posted is added or replaced, a null removes an answer. The shape of every value is checked against its question,
    /// and an answer to a question the other answers now hide is dropped.
    /// </summary>
    private async Task<ServiceResult<MsTaskView>> SaveCoreAsync(MsAssignment a, IReadOnlyDictionary<string, JsonElement> posted, CancellationToken ct)
    {
        if (a.Status == MsAssignmentStatus.Submitted) return Fail<MsTaskView>(Failure.Conflict, "This task is already submitted.");
        var c = (await checklists.GetAsync(a.ChecklistId, ct))!;
        var problems = new List<string>();
        var map = await AnswerMapAsync(a.Id, ct);
        foreach (var (qid, value) in posted)
        {
            var q = c.Questions.FirstOrDefault(x => x.Id == qid);
            if (q is null) { problems.Add($"There is no question '{qid}'."); continue; }
            if (value.ValueKind == JsonValueKind.Null) { map.Remove(qid); continue; }
            if (MsDynamic.CheckValue(q, value) is { } why) { problems.Add($"{qid}: {why}"); continue; }
            map[qid] = value.Clone();
        }
        if (problems.Count > 0) return ServiceResult<MsTaskView>.Fail(Failure.Invalid, "Some answers cannot be saved.", problems);
        var kept = MsDynamic.Effective(c.Questions, map);
        var now = clock.UtcNow;
        await store.ReplaceAnswersAsync(a.Id, kept.Select(k => new MsAnswer(a.Id, k.Key, k.Value, now)).ToList(), ct);
        var next = a.Status == MsAssignmentStatus.Sent ? a with { Status = MsAssignmentStatus.InProgress } : a;
        if (next != a) await store.UpdateAsync(next, ct);
        return ServiceResult<MsTaskView>.Ok(await ViewAsync(next, ct));
    }

    /// <summary>Required visible questions must be answered. Score and critical failures are recomputed here from the stored answers; a score sent by the page is never read.</summary>
    private async Task<ServiceResult<MsSubmitResult>> SubmitCoreAsync(MsAssignment a, CancellationToken ct)
    {
        if (a.Status == MsAssignmentStatus.Submitted) return Fail<MsSubmitResult>(Failure.Conflict, "This task is already submitted.");
        var c = (await checklists.GetAsync(a.ChecklistId, ct))!;
        var answers = MsDynamic.Effective(c.Questions, await AnswerMapAsync(a.Id, ct));
        var missing = MsDynamic.Missing(c.Questions, answers);
        if (missing.Count > 0) return ServiceResult<MsSubmitResult>.Fail(Failure.Invalid, "Some required questions are not answered.", missing.Select(m => $"Answer question '{m}'.").ToList());
        var r = MsDynamic.Score(c.Questions, answers);
        var severity = MsDynamic.Severity(r.Score, r.CriticalFailure);
        var next = a with { Status = MsAssignmentStatus.Submitted, SubmittedAt = clock.UtcNow, Score = r.Score, CriticalFailure = r.CriticalFailure, CriticalQuestionIds = r.CriticalQuestionIds, Severity = severity, TokenHash = null };
        await store.UpdateAsync(next, ct);
        return ServiceResult<MsSubmitResult>.Ok(new MsSubmitResult(r.Score, r.CriticalFailure, severity));
    }
}
