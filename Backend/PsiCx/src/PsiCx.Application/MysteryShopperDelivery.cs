using System.Security.Cryptography;
using System.Text.Json;
using PsiCx.Domain;
using PsiCx.Rules;

namespace PsiCx.Application;

/// <summary>30 Nov: where the visit happens. The environment is required, the product defaults to the checklist's, the branch is required for an in-person channel.</summary>
public sealed record MsDistribute(string ChecklistId, string? ScenarioId, string ShopperId, DateTimeOffset DueAt, MsDelivery Delivery,
    string? EnvId = null, string? Product = null, string? BranchId = null);

/// <summary>A row moved from the old collection ms-assignments (ids kept). An empty environment is kept and listed in the report for the CX manager to fix.</summary>
public sealed record MsAssignmentImportRow(string Id, string ChecklistId, string? ScenarioId, string ShopperId, DateTimeOffset DueAt, MsDelivery? Delivery,
    DateTimeOffset? SentAt, string? Status, int? Score, string? EnvId, string? Product, string? BranchId);

public sealed record MsAssignmentImportReport(int Imported, int Skipped, IReadOnlyList<string> MissingEnvironment);

/// <summary>30 Nov: a shopper as the distribution form lists them: an active portal user with the Shopper role, and their record so far.</summary>
public sealed record MsShopperRow(string Id, string Name, string Email, bool Active, int Sent, int Completed, int OnTime);

/// <summary>The task and, for the link modes only, the token: shown once to whoever sends the message, stored as a hash.</summary>
public sealed record MsDistributed(MsAssignment Assignment, string? Token);

/// <summary>What a shopper sees of an answer: no score, no weight, no critical flag, no "fails".</summary>
public sealed record MsTaskOption(string Id, string LabelEn, string LabelAr);
public sealed record MsTaskQuestion(string Id, int Position, string TextEn, string TextAr, MsQuestionType Type, IReadOnlyList<MsTaskOption>? Options, bool Required, MsShowIf? ShowIf, IReadOnlyList<MsAccept>? Accept);
public sealed record MsTaskScenario(string TitleEn, string TitleAr);
/// <summary>30 Nov: the target area (environment and branch names) is shown so the shopper knows where to go; never the score or the critical flag.</summary>
public sealed record MsTaskView(
    string AssignmentId, string NameEn, string NameAr, MsChannel Channel, MsTaskScenario? Scenario, DateTimeOffset DueAt, MsAssignmentStatus Status,
    IReadOnlyList<MsTaskQuestion> Questions, IReadOnlyDictionary<string, JsonElement> Answers, Bi? EnvName = null, Bi? BranchName = null, string? ReturnNote = null);

public sealed record MsSubmitResult(int? Score, bool CriticalFailure, string Severity);

/// <summary>A task as the CX side reads it: the version it was sent with, the stored answers and the score recomputed from them.</summary>
public sealed record MsAssignmentDetail(MsAssignment Assignment, MsChecklist Checklist, IReadOnlyDictionary<string, JsonElement> Answers, MsScoreResult Result, IReadOnlyList<string> Missing);

/// <summary>
/// Delivery to the shopper and the shopper's side of a task (29 Nov): the five delivery modes, the token page, My tasks, saving as they go, and the submit that recomputes the score on the server.
/// The WhatsApp Flow generation, the Meta templates and the message senders are separate pieces; this service only creates the task and its token.
/// </summary>
public sealed class MsAssignmentService(IMsAssignmentStore store, IMsChecklistStore checklists, IMsScenarioStore scenarios, IUserStore users, MsAccessGate gate, AuditService audit, IClock clock,
    ISettingsStore? settings = null, ShopperCaseService? cases = null)
{
    private Task<IReadOnlyList<MsBranch>> BranchesAsync(CancellationToken ct) => MsBranches.CurrentAsync(settings, ct);

    /// <summary>The branch name, resolved from ms_branches when read (also for a switched-off branch); never stored.</summary>
    private static MsAssignment Named(MsAssignment a, IReadOnlyList<MsBranch> list) => a with { BranchName = MsBranches.Find(list, a.BranchId)?.Name };

    /// <summary>The environment manager sees only the visits of their environment (same rule as the cases).</summary>
    private static bool Sees(Actor a, MsAssignment x) => a.Role != RoleId.Envmgmt || a.Env is null || string.Equals(x.EnvId, a.Env.Value.ToString(), StringComparison.OrdinalIgnoreCase);

    private static string Wire<T>(T e) where T : struct, Enum => e.ToString().ToLowerInvariant();

    /// <summary>The place rules of a new visit (spec 4.2). Returns the cleaned place or the message of the 400.</summary>
    private async Task<(string Env, string Product, string? Branch, Bi? BranchName, string? Problem)> PlaceAsync(Actor actor, MsChecklist c, MsDistribute d, CancellationToken ct)
    {
        var env = d.EnvId?.Trim().ToLowerInvariant() ?? "";
        if (!MsBranches.Envs.Contains(env)) return ("", "", null, null, "Choose the environment of the visit.");
        if (actor.Role == RoleId.Envmgmt && actor.Env is { } own && Wire(own) != env) return ("", "", null, null, "You send visits in your own environment only.");
        var product = string.IsNullOrWhiteSpace(d.Product) ? Wire(c.Product) : d.Product.Trim().ToLowerInvariant();
        // the live products for now: PSI Real Estate and After-Sales
        if (product is not ("re" or "af")) return ("", "", null, null, "Choose the product being tested.");
        var branchId = string.IsNullOrWhiteSpace(d.BranchId) ? null : d.BranchId.Trim();
        if (branchId is null)
            return MsBranches.NeedsBranch(c.Channel) ? ("", "", null, null, "A visit in person needs its branch or gallery.") : (env, product, null, null, null);
        var br = (await BranchesAsync(ct)).FirstOrDefault(b => b.Id == branchId);
        if (br is null) return ("", "", null, null, "No such branch.");
        if (!br.Active) return ("", "", null, null, "This branch is switched off.");
        if (br.EnvId != env) return ("", "", null, null, "The branch is in another environment.");
        return (env, product, br.Id, br.Name, null);
    }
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
        var place = await PlaceAsync(actor!, c, d, ct);
        if (place.Problem is { } problem) return Fail<MsDistributed>(Failure.Invalid, problem);
        string? token = IsLink(d.Delivery) ? NewToken() : null;
        var a = new MsAssignment("ms-" + Guid.NewGuid().ToString("N")[..12], c.Id, d.ScenarioId, shopper.Id, d.DueAt, d.Delivery,
            token is null ? null : InviteToken.Hash(token), token is null ? null : d.DueAt + TokenGrace, MsAssignmentStatus.Sent, now, actor!.UserId, null, null, false, null, null,
            place.Env, place.Product, place.Branch);
        await store.AddAsync(a, ct);
        var envBi = MsBranches.EnvNameBi(place.Env);
        var whereEn = $" · {envBi.En}" + (place.BranchName is { } bn ? $" · {(bn.En.Length > 0 ? bn.En : bn.Ar)}" : "");
        var whereAr = $" · {envBi.Ar}" + (place.BranchName is { } bn2 ? $" · {(bn2.Ar.Length > 0 ? bn2.Ar : bn2.En)}" : "");
        await audit.RecordAsync(actor, AuditKind.Action, new Bi($"Sent a Mystery shopper task ({MsWire(d.Delivery)}) from '{(c.NameEn.Length > 0 ? c.NameEn : c.NameAr)}' version {c.Version}{whereEn}", $"أرسل مهمة متسوق سري من '{(c.NameEn.Length > 0 ? c.NameEn : c.NameAr)}' الإصدار {c.Version}{whereAr}"), MsChecklistService.Path, ct);
        return ServiceResult<MsDistributed>.Ok(new MsDistributed(a with { BranchName = place.BranchName }, token));
    }

    public async Task<ServiceResult<IReadOnlyList<MsAssignment>>> ListAsync(Actor? actor, MsAssignmentStatus? status, CancellationToken ct = default, string? envId = null)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return Fail<IReadOnlyList<MsAssignment>>(g.Error!.Value, g.Message!);
        var branches = await BranchesAsync(ct);
        var env = envId?.Trim().ToLowerInvariant();
        return ServiceResult<IReadOnlyList<MsAssignment>>.Ok((await store.ListAsync(ct))
            .Where(a => (status is null || a.Status == status) && Sees(actor!, a) && (string.IsNullOrEmpty(env) || a.EnvId == env))
            .OrderByDescending(a => a.CreatedAt).Select(a => Named(a, branches)).ToList());
    }

    public async Task<ServiceResult<MsAssignmentDetail>> DetailAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return Fail<MsAssignmentDetail>(g.Error!.Value, g.Message!);
        var a = await store.GetAsync(id, ct);
        if (a is null || !Sees(actor!, a)) return Fail<MsAssignmentDetail>(Failure.NotFound, "No such task.");
        var c = (await checklists.GetAsync(a.ChecklistId, ct))!;
        var answers = await AnswerMapAsync(a.Id, ct);
        var eff = MsDynamic.Effective(c.Questions, answers);
        return ServiceResult<MsAssignmentDetail>.Ok(new MsAssignmentDetail(Named(a, await BranchesAsync(ct)), c, eff, MsDynamic.Score(c.Questions, eff), MsDynamic.Missing(c.Questions, eff)));
    }

    private async Task<Dictionary<string, JsonElement>> AnswerMapAsync(string assignmentId, CancellationToken ct) =>
        (await store.AnswersAsync(assignmentId, ct)).ToDictionary(x => x.QuestionId, x => x.Value);

    /// <summary>The shoppers the CX side sends visits to: active portal users with the Shopper role (invited by the Super admin), with their record.</summary>
    public async Task<ServiceResult<IReadOnlyList<MsShopperRow>>> ShoppersAsync(Actor? actor, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return Fail<IReadOnlyList<MsShopperRow>>(g.Error!.Value, g.Message!);
        var all = await store.ListAsync(ct);
        var rows = (await users.ListAsync(ct)).Where(u => u.RoleId == RoleId.Shopper && u.Status != UserStatus.Invited).Select(u =>
        {
            var mine = all.Where(a => a.ShopperId == u.Id).ToList();
            var done = mine.Where(a => a.SubmittedAt is not null).ToList();
            return new MsShopperRow(u.Id, u.Name, u.Email, u.Status == UserStatus.Active, mine.Count, done.Count, done.Count(a => a.SubmittedAt <= a.DueAt));
        }).OrderBy(r => r.Name).ToList();
        return ServiceResult<IReadOnlyList<MsShopperRow>>.Ok(rows);
    }

    /// <summary>
    /// 30 Nov: the CX side reviews a submitted visit. Approved is final. Returned goes back to the shopper with the note, to complete again;
    /// a link delivery gets a new link (shown once, like the first). The case a critical visit opened is not touched (one case per visit).
    /// </summary>
    public async Task<ServiceResult<MsDistributed>> ReviewAsync(Actor? actor, string id, bool approve, string? note, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return Fail<MsDistributed>(g.Error!.Value, g.Message!);
        var a = await store.GetAsync(id, ct);
        if (a is null || !Sees(actor!, a)) return Fail<MsDistributed>(Failure.NotFound, "No such task.");
        if (a.Status != MsAssignmentStatus.Submitted) return Fail<MsDistributed>(Failure.Conflict, "Only a submitted visit is reviewed.");
        var text = note?.Trim();
        if (!approve && string.IsNullOrEmpty(text)) return Fail<MsDistributed>(Failure.Invalid, "Say what the shopper should complete.");
        if (text is { Length: > 2000 }) return Fail<MsDistributed>(Failure.Invalid, "Keep the note under 2,000 characters.");
        var now = clock.UtcNow;
        string? token = !approve && IsLink(a.Delivery) ? NewToken() : null;
        var next = a with
        {
            Status = approve ? MsAssignmentStatus.Approved : MsAssignmentStatus.Returned,
            ReviewNote = string.IsNullOrEmpty(text) ? null : text, ReviewedBy = actor!.UserId, ReviewedAt = now, BranchName = null,
            TokenHash = token is null ? a.TokenHash : InviteToken.Hash(token),
            TokenExpiresAt = token is null ? a.TokenExpiresAt : (a.DueAt > now ? a.DueAt : now.AddDays(1)) + TokenGrace,
        };
        await store.UpdateAsync(next, ct);
        var c = await checklists.GetAsync(a.ChecklistId, ct);
        var name = c is null ? a.ChecklistId : c.NameEn.Length > 0 ? c.NameEn : c.NameAr;
        await audit.RecordAsync(actor, AuditKind.Action, approve
            ? new Bi($"Mystery shopper visit '{name}' ({a.Id}) approved", $"اعتُمدت زيارة التسوق السري '{name}' ({a.Id})")
            : new Bi($"Mystery shopper visit '{name}' ({a.Id}) returned to the shopper · \"{text}\"", $"أُعيدت زيارة التسوق السري '{name}' ({a.Id}) للمتسوق · \"{text}\""), MsChecklistService.Path, ct);
        return ServiceResult<MsDistributed>.Ok(new MsDistributed(Named(next, await BranchesAsync(ct)), token));
    }

    private static string MsWire(MsDelivery d) => d switch
    {
        MsDelivery.WaFlow => "wa_flow", MsDelivery.WaLink => "wa_link", MsDelivery.SmsLink => "sms_link", MsDelivery.EmailLink => "email_link", _ => "portal",
    };

    /// <summary>
    /// One-time move of the rows the screens kept in the collection ms-assignments (spec 4.4), ids kept. CX manager or Super admin [Proposed].
    /// A row with a place keeps it; without a product it takes the checklist's; without an environment it is moved with an empty one and listed
    /// in the report for the CX manager to fix. Rows whose checklist is not on the server, or whose id is already there, are skipped.
    /// </summary>
    public async Task<ServiceResult<MsAssignmentImportReport>> ImportAsync(Actor? actor, IReadOnlyList<MsAssignmentImportRow> rows, CancellationToken ct = default)
    {
        if (actor is null) return Fail<MsAssignmentImportReport>(Failure.Unauthenticated, "Sign in first.");
        if (actor.Role is not (RoleId.Cxmgr or RoleId.Admin)) return Fail<MsAssignmentImportReport>(Failure.Forbidden, "Only the CX manager or the Super admin moves the visits.");
        int done = 0, skipped = 0;
        var missing = new List<string>();
        var branches = await BranchesAsync(ct);
        foreach (var r in rows)
        {
            if (string.IsNullOrWhiteSpace(r.Id) || await store.GetAsync(r.Id, ct) is not null || await checklists.GetAsync(r.ChecklistId, ct) is not { } c) { skipped++; continue; }
            var env = r.EnvId?.Trim().ToLowerInvariant() ?? "";
            if (!MsBranches.Envs.Contains(env)) { env = ""; missing.Add(r.Id); }
            var product = string.IsNullOrWhiteSpace(r.Product) ? Wire(c.Product) : r.Product.Trim().ToLowerInvariant();
            var branch = MsBranches.Find(branches, r.BranchId)?.Id;
            var status = r.Status switch { "submitted" or "review" or "approved" or "returned" => MsAssignmentStatus.Submitted, "sent" => MsAssignmentStatus.Sent, _ => MsAssignmentStatus.InProgress };
            var at = r.SentAt ?? clock.UtcNow;
            await store.AddAsync(new MsAssignment(r.Id, c.Id, string.IsNullOrWhiteSpace(r.ScenarioId) ? null : r.ScenarioId, r.ShopperId, r.DueAt, r.Delivery ?? MsDelivery.Portal,
                null, null, status, at, actor.UserId, status == MsAssignmentStatus.Submitted ? at : null, r.Score, false, null, null, env, product, branch), ct);
            done++;
        }
        await audit.RecordAsync(actor, AuditKind.Action, new Bi(
            $"Moved {done} mystery shopper visits to the server" + (missing.Count > 0 ? $"; {missing.Count} without an environment to fix" : ""),
            $"نُقلت {done} من زيارات التسوق السري إلى الخادم" + (missing.Count > 0 ? $"؛ {missing.Count} بلا بيئة تحتاج تصحيحاً" : "")), MsChecklistService.Path, ct);
        return ServiceResult<MsAssignmentImportReport>.Ok(new MsAssignmentImportReport(done, skipped, missing));
    }

    // ---- the shopper's side ----

    /// <summary>My tasks: only the signed-in shopper's own, whatever the delivery mode.</summary>
    public async Task<ServiceResult<IReadOnlyList<MsAssignment>>> MineAsync(Actor? actor, CancellationToken ct = default)
    {
        if (actor is null) return Fail<IReadOnlyList<MsAssignment>>(Failure.Unauthenticated, "Sign in first.");
        if (actor.Role != RoleId.Shopper) return Fail<IReadOnlyList<MsAssignment>>(Failure.Forbidden, "My tasks are for shoppers.");
        // 30 Nov: the shopper sees where to go (branch name), never the score, the critical flag or the severity
        var branches = await BranchesAsync(ct);
        return ServiceResult<IReadOnlyList<MsAssignment>>.Ok((await store.ListAsync(ct)).Where(a => a.ShopperId == actor.UserId).OrderBy(a => a.DueAt)
            .Select(a => Named(a, branches) with { Score = null, CriticalFailure = false, CriticalQuestionIds = null, Severity = null, TokenHash = null }).ToList());
    }

    private async Task<ServiceResult<MsAssignment>> ByTokenAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return Fail<MsAssignment>(Failure.NotFound, "This link is not valid.");
        var a = await store.GetByTokenHashAsync(InviteToken.Hash(token.Trim()), ct);
        if (a is null || a.Status is MsAssignmentStatus.Submitted or MsAssignmentStatus.Approved) return Fail<MsAssignment>(Failure.NotFound, "This link is not valid.");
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
        var envName = string.IsNullOrEmpty(a.EnvId) ? null : MsBranches.EnvNameBi(a.EnvId);
        var branch = MsBranches.Find(await BranchesAsync(ct), a.BranchId)?.Name;
        return new MsTaskView(a.Id, c.NameEn, c.NameAr, c.Channel, sc is null ? null : new MsTaskScenario(sc.TitleEn, sc.TitleAr), a.DueAt, a.Status, qs, answers, envName, branch, a.Status == MsAssignmentStatus.Returned ? a.ReviewNote : null);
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
        if (a.Status is MsAssignmentStatus.Submitted or MsAssignmentStatus.Approved) return Fail<MsTaskView>(Failure.Conflict, "This task is already submitted.");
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
        if (a.Status is MsAssignmentStatus.Submitted or MsAssignmentStatus.Approved) return Fail<MsSubmitResult>(Failure.Conflict, "This task is already submitted.");
        var c = (await checklists.GetAsync(a.ChecklistId, ct))!;
        var answers = MsDynamic.Effective(c.Questions, await AnswerMapAsync(a.Id, ct));
        var missing = MsDynamic.Missing(c.Questions, answers);
        if (missing.Count > 0) return ServiceResult<MsSubmitResult>.Fail(Failure.Invalid, "Some required questions are not answered.", missing.Select(m => $"Answer question '{m}'.").ToList());
        var r = MsDynamic.Score(c.Questions, answers);
        var severity = MsDynamic.Severity(r.Score, r.CriticalFailure);
        var next = a with { Status = MsAssignmentStatus.Submitted, SubmittedAt = clock.UtcNow, Score = r.Score, CriticalFailure = r.CriticalFailure, CriticalQuestionIds = r.CriticalQuestionIds, Severity = severity, TokenHash = null, BranchName = null };
        await store.UpdateAsync(next, ct);
        // 30 Nov: a critical visit opens its case (one per visit; medium and low open none)
        if (cases is not null && severity == "critical")
        {
            var sc = next.ScenarioId is { } sid ? await scenarios.GetAsync(sid, ct) : null;
            await cases.OpenFromVisitAsync(new ShopperVisitInput(next, c, sc, answers, r, MsBranches.Find(await BranchesAsync(ct), next.BranchId)?.Name), ct);
        }
        return ServiceResult<MsSubmitResult>.Ok(new MsSubmitResult(r.Score, r.CriticalFailure, severity));
    }
}
