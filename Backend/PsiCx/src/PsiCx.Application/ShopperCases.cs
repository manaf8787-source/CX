using System.Text.Json;
using PsiCx.Domain;
using PsiCx.Rules;
using PsiCx.Rules.Access;

namespace PsiCx.Application;

public interface IShopperCaseStore
{
    Task<IReadOnlyList<ShopperCase>> ListAsync(CancellationToken ct = default);
    Task<ShopperCase?> GetAsync(string id, CancellationToken ct = default);
    /// <summary>Saves the next copy only if the stored one still has <paramref name="expectedRev"/> (someone else may have saved first).</summary>
    Task<bool> TryReplaceAsync(ShopperCase next, int expectedRev, CancellationToken ct = default);
    /// <summary>Inserts the cases whose ids are new; returns how many.</summary>
    Task<int> ImportAsync(IReadOnlyList<ShopperCase> items, CancellationToken ct = default);
}

/// <summary>
/// What the CX manager set on the Mystery shopper workflow page (setting shopper_workflow), read by the server. 30 Nov: who proposes a case's
/// actions (<c>agent</c>, the default, or <c>cx_team</c>) and the critical clocks a case opened by a visit gets.
/// </summary>
public sealed record ShopperWorkflow(bool CxReviewRequired, IReadOnlyDictionary<EnvId, RoleId> OwnerByEnv, bool CommentOnApprove, int EscalateAfterDays = 3, int RemindBeforeDays = 1,
    string ActionsProposedBy = "agent", int CriticalRespondDays = 1, int CriticalResolveDays = 5)
{
    public static readonly ShopperWorkflow Default = new(true, new Dictionary<EnvId, RoleId>(), true);
    public RoleId OwnerOf(ShopperCase c) => OwnerOf(c.EnvId);
    public RoleId OwnerOf(EnvId env) => OwnerByEnv.TryGetValue(env, out var r) ? r : RoleId.Envmgmt;
    /// <summary>With the owner: checked by the CX manager (or no review), and, for a case opened by a visit, its actions checked by the CX side.</summary>
    public bool WithOwner(ShopperCase c) => (c.Status == ShopperCaseStatus.OwnerDecision || (!CxReviewRequired && c.Status == ShopperCaseStatus.Open)) && c.ActionsReady != false;
    public bool AwaitingCxReview(ShopperCase c) => CxReviewRequired && c.Status == ShopperCaseStatus.Open;
    /// <summary>Still with the CX side: waiting for the review, or for its actions to be checked. The actions can be edited only then.</summary>
    public bool WithCx(ShopperCase c) => c.Status == ShopperCaseStatus.Open && !WithOwner(c);
    public bool ReadyToClose(ShopperCase c) =>
        WithOwner(c) && c.ProposedActions.All(p => p.Decision != ShopperDecision.Pending && (p.Decision == ShopperDecision.Rejected || p.DoneAt is not null));
}

public sealed record ShopperDecide(ShopperDecision Decision, string? Note, string? PlannedFor, ShopperDelivery? DeliveredBy, bool ToHr, string? By);

/// <summary>
/// The mystery shopper case workflow on the server (29 Nov, owner): the CX manager checks the evidence, the owner of the environment
/// decides each proposed action with a comment, an HR referral (or any action the owner escalates) goes to the HR officer, L&amp;D plans
/// the trainings sent to it, nothing is marked done without a comment, and the CX manager closes. Every step writes the audit log here.
/// Same rules as the screen had (services/queries.ts); the server now enforces them.
/// </summary>
public sealed class ShopperCaseService(IShopperCaseStore store, ICollectionStore collections, AuditService audit, IClock clock, ISettingsStore? settings = null, IShopperActionDrafter? drafter = null)
{
    private readonly IShopperActionDrafter _drafter = drafter ?? new RuleShopperActionDrafter();
    public const string CasesPath = "/actions/shopper-cases";
    private const string Collection = "shopper-cases";

    public async Task<ShopperWorkflow> WorkflowAsync(CancellationToken ct = default)
    {
        // 30 Nov: the setting shopper_workflow (versioned, the CX manager's); the collection the screens kept before, until it is moved
        var saved = settings is null ? null : await settings.CurrentAsync(SettingKeys.ShopperWorkflow, ct);
        var value = saved?.Value ?? (await collections.GetAsync("store-shopperworkflow", ct))?.Value;
        if (value is not { } doc || doc.ValueKind != JsonValueKind.Object || !doc.TryGetProperty("config", out var c) || c.ValueKind != JsonValueKind.Object)
            return ShopperWorkflow.Default;
        var review = !c.TryGetProperty("cxReviewRequired", out var r) || r.ValueKind != JsonValueKind.False;
        var comment = !c.TryGetProperty("commentOnApprove", out var m) || m.ValueKind != JsonValueKind.False;
        var owners = new Dictionary<EnvId, RoleId>();
        if (c.TryGetProperty("ownerByEnv", out var o) && o.ValueKind == JsonValueKind.Object)
            foreach (var p in o.EnumerateObject())
                if (Enum.TryParse<EnvId>(p.Name, true, out var env) && p.Value.ValueKind == JsonValueKind.String
                    && Enum.TryParse<RoleId>(p.Value.GetString(), true, out var role) && role is RoleId.Envmgmt or RoleId.Teamlead or RoleId.Aslead)
                    owners[env] = role;
        static int Int(JsonElement o, string n, int d) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(n, out var v) && v.TryGetInt32(out var x) && x is >= 0 and <= 60 ? x : d;
        // 30 Nov: a saved version without the field reads as "agent"
        var proposedBy = c.TryGetProperty("actionsProposedBy", out var pb) && pb.ValueKind == JsonValueKind.String && pb.GetString() == "cx_team" ? "cx_team" : "agent";
        var critical = c.TryGetProperty("clocks", out var k) && k.ValueKind == JsonValueKind.Object && k.TryGetProperty("critical", out var kc) ? kc : default;
        return new ShopperWorkflow(review, owners, comment, Int(c, "escalateAfterDays", 3), Int(c, "remindBeforeDays", 1),
            proposedBy, Int(critical, "respondDays", 1), Int(critical, "resolveDays", 5));
    }

    /// <summary>
    /// Who reads which cases [Proposed]: the roles that read the case list read every case, except the environment manager (their own
    /// environment), L&amp;D (the cases with a training sent to it) and the HR officer (the cases with an HR referral). An owner sees a
    /// case only after the CX manager checked the evidence.
    /// </summary>
    public async Task<ServiceResult<IReadOnlyList<ShopperCase>>> ListAsync(Actor? actor, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<IReadOnlyList<ShopperCase>>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!CollectionAccess.CanRead(Collection, actor.Role)) return ServiceResult<IReadOnlyList<ShopperCase>>.Fail(Failure.Forbidden, "The mystery shopper cases are not open to this role.");
        var wf = await WorkflowAsync(ct);
        var all = await store.ListAsync(ct);
        return ServiceResult<IReadOnlyList<ShopperCase>>.Ok(all.Where(c => Sees(actor, wf, c)).ToList());
    }

    private static bool Sees(Actor a, ShopperWorkflow wf, ShopperCase c) => a.Role switch
    {
        RoleId.Envmgmt => (a.Env is null || a.Env == c.EnvId) && !wf.AwaitingCxReview(c) && c.ActionsReady != false,
        RoleId.Teamlead or RoleId.Aslead => !wf.AwaitingCxReview(c) && c.ActionsReady != false,
        RoleId.Ld => c.ProposedActions.Any(p => p.DeliveredBy == ShopperDelivery.Ld),
        RoleId.Hrofficer => c.ProposedActions.Any(p => p.Hr is not null),
        _ => true,
    };

    private static bool IsOwner(Actor a, ShopperWorkflow wf, ShopperCase c)
    {
        var owner = wf.OwnerOf(c);
        if (a.Role != owner) return false;
        return owner != RoleId.Envmgmt || a.Env is null || a.Env == c.EnvId;
    }

    private static string Ref(ShopperCase c) => c.Id.ToUpperInvariant();
    private static string Clip(string? t, int n = 140) => t is null ? "" : t.Length > n ? t[..(n - 1)] + "…" : t;

    private async Task<ServiceResult<ShopperCase>> Save(ShopperCase before, ShopperCase next, Actor a, Bi line, CancellationToken ct)
    {
        next = next with { Rev = before.Rev + 1 };
        if (!await store.TryReplaceAsync(next, before.Rev, ct))
            return ServiceResult<ShopperCase>.Fail(Failure.Conflict, "Someone changed this case first. Reload and try again.");
        await audit.RecordAsync(a, AuditKind.Action, line, CasesPath, ct);
        return ServiceResult<ShopperCase>.Ok(next);
    }

    private async Task<(ShopperCase? Case, ServiceResult<ShopperCase>? Fail)> Load(Actor? actor, string id, CancellationToken ct)
    {
        if (actor is null) return (null, ServiceResult<ShopperCase>.Fail(Failure.Unauthenticated, "Sign in first."));
        var c = await store.GetAsync(id, ct);
        if (c is null) return (null, ServiceResult<ShopperCase>.Fail(Failure.NotFound, "No such mystery shopper case."));
        return (c, null);
    }

    private static ServiceResult<ShopperCase> No(string why) => ServiceResult<ShopperCase>.Fail(Failure.Forbidden, why);
    private static ServiceResult<ShopperCase> Bad(string why) => ServiceResult<ShopperCase>.Fail(Failure.Invalid, why);
    private static ServiceResult<ShopperCase> Late(string why) => ServiceResult<ShopperCase>.Fail(Failure.Conflict, why);

    /// <summary>The CX manager checks the evidence. Approved: the case goes to its owner. Returned: it waits for more evidence.</summary>
    public async Task<ServiceResult<ShopperCase>> ReviewAsync(Actor? actor, string id, bool approve, string? note, string? by, CancellationToken ct = default)
    {
        var (c, fail) = await Load(actor, id, ct);
        if (fail is not null) return fail;
        if (actor!.Role != RoleId.Cxmgr) return No("Only the CX manager checks the evidence.");
        if (c!.Status != ShopperCaseStatus.Open) return Late("This case was already checked.");
        if (!approve && string.IsNullOrWhiteSpace(note)) return Bad("Say what evidence is missing.");
        // 30 Nov: the case reaches its owner with at least one action (the CX team writes them when they are not drafted by the agent)
        if (approve && c.ProposedActions.Count == 0) return Bad("Add at least one action before the review.");
        var now = clock.UtcNow;
        var next = c with
        {
            ActionsReady = approve && c.ActionsReady == false ? true : c.ActionsReady,
            CxReview = new ShopperCxReview(by ?? "CX manager", now, string.IsNullOrWhiteSpace(note) ? null : note.Trim(), approve ? null : true),
            Status = approve ? ShopperCaseStatus.OwnerDecision : c.Status,
            RespondedAt = approve ? c.RespondedAt ?? now : c.RespondedAt,
        };
        var line = approve
            ? new Bi($"Mystery shopper {Ref(c)}: evidence checked, sent to the owner · \"{Clip(note)}\"", $"التسوق السري {Ref(c)}: تم التحقق من الأدلة وأُرسلت للمالك · \"{Clip(note)}\"")
            : new Bi($"Mystery shopper {Ref(c)}: sent back for more evidence · \"{Clip(note)}\"", $"التسوق السري {Ref(c)}: أُعيدت لطلب أدلة إضافية · \"{Clip(note)}\"");
        return await Save(c, next, actor, line, ct);
    }

    /// <summary>
    /// The owner decides one proposed action, always with a comment (owner, 24 Nov). An approved HR referral, or any action the owner
    /// escalates to HR, goes to the HR officer and makes the case a conduct case (29 Nov).
    /// </summary>
    public async Task<ServiceResult<ShopperCase>> DecideAsync(Actor? actor, string id, int n, ShopperDecide d, CancellationToken ct = default)
    {
        var (c, fail) = await Load(actor, id, ct);
        if (fail is not null) return fail;
        var wf = await WorkflowAsync(ct);
        if (!IsOwner(actor!, wf, c!)) return No("Only the owner of this case decides its actions.");
        if (!wf.WithOwner(c!)) return Late("This case is not with its owner.");
        var line = c!.ProposedActions.FirstOrDefault(p => p.N == n);
        if (line is null) return ServiceResult<ShopperCase>.Fail(Failure.NotFound, "No such action on this case.");
        if (line.Decision != ShopperDecision.Pending) return Late("This action was already decided.");
        if (d.Decision == ShopperDecision.Pending) return Bad("Approve, approve with changes, or reject.");
        var note = d.Note?.Trim();
        if (string.IsNullOrEmpty(note) && (wf.CommentOnApprove || d.Decision != ShopperDecision.Confirmed)) return Bad("A comment is required for every decision.");
        if (note is { Length: > 2000 }) return Bad("Keep the comment under 2,000 characters.");

        var now = clock.UtcNow;
        var rejected = d.Decision == ShopperDecision.Rejected;
        var delivered = rejected ? null : line.Kind == ShopperActionKind.Training ? d.DeliveredBy : null;
        var next = line with
        {
            Decision = d.Decision,
            DecisionNote = note,
            PlannedFor = rejected ? null : d.PlannedFor,
            DecidedBy = d.By ?? actor!.Role.ToString(),
            DecidedAt = now,
            DeliveredBy = delivered,
            Ld = delivered == ShopperDelivery.Ld ? new ShopperLd(ShopperLdStatus.Requested) : null,
            Hr = null,
        };
        var conduct = c.IsConductIssue;
        if ((line.Kind == ShopperActionKind.Hr || d.ToHr) && !rejected)
        {
            var escalated = line.Kind != ShopperActionKind.Hr;
            next = next with { Hr = new ShopperHr(ShopperHrStatus.Referred, now, Escalated: escalated ? true : null) };
            if (escalated) next = next with { DeliveredBy = null, Ld = null };
            conduct = true;
        }
        var updated = c with { ProposedActions = c.ProposedActions.Select(p => p.N == n ? next : p).ToList(), IsConductIssue = conduct };

        var (en, ar) = d.Decision switch
        {
            ShopperDecision.Confirmed => ("approved", "اعتمد"),
            ShopperDecision.Modified => ("approved with changes", "اعتمد بتعديل"),
            _ => ("rejected", "رفض"),
        };
        var hrEn = next.Hr is null ? "" : next.Hr.Escalated == true ? " and escalated it to HR" : " and referred it to HR";
        var hrAr = next.Hr is null ? "" : next.Hr.Escalated == true ? " وصعّده للموارد البشرية" : " وأحاله للموارد البشرية";
        return await Save(c, updated, actor!, new Bi(
            $"Mystery shopper {Ref(c)}: {en} action {n}{hrEn} · \"{Clip(note)}\"",
            $"التسوق السري {Ref(c)}: {ar} الإجراء {n}{hrAr} · \"{Clip(note)}\""), ct);
    }

    /// <summary>
    /// Marks an approved action done, always with a comment (owner, 29 Nov: no closure without comments). An action with HR is closed by
    /// the HR officer (or the HR manager); a training L&amp;D planned is closed by L&amp;D; anything else by the owner.
    /// </summary>
    public async Task<ServiceResult<ShopperCase>> MarkDoneAsync(Actor? actor, string id, int n, string? note, string? by, CancellationToken ct = default)
    {
        var (c, fail) = await Load(actor, id, ct);
        if (fail is not null) return fail;
        if (string.IsNullOrWhiteSpace(note)) return Bad("A comment is required to mark an action done.");
        var line = c!.ProposedActions.FirstOrDefault(p => p.N == n);
        if (line is null) return ServiceResult<ShopperCase>.Fail(Failure.NotFound, "No such action on this case.");
        if (line.Decision is not (ShopperDecision.Confirmed or ShopperDecision.Modified)) return Late("Only an approved action is marked done.");
        if (line.DoneAt is not null) return Late("This action is already done.");
        var wf = await WorkflowAsync(ct);
        var a = actor!;
        if (line.Hr is not null)
        {
            if (a.Role is not (RoleId.Hrofficer or RoleId.Hrmgr)) return No("The HR officer closes the actions sent to HR.");
        }
        else if (line.DeliveredBy == ShopperDelivery.Ld)
        {
            if (a.Role != RoleId.Ld) return No("Learning and Development closes the trainings it delivers.");
            if (line.Ld?.Status != ShopperLdStatus.Scheduled) return Late("Plan the training first.");
        }
        else if (!IsOwner(a, wf, c) || !wf.WithOwner(c)) return No("Only the owner of this case marks this action done.");

        var now = clock.UtcNow;
        var text = note.Trim();
        var next = line with
        {
            DoneAt = now,
            DoneNote = text,
            Ld = line.Ld is null ? null : line.Ld with { Status = ShopperLdStatus.Done },
            Hr = line.Hr is null ? null : line.Hr with { Status = ShopperHrStatus.Done, By = by ?? "HR officer", DoneAt = now },
        };
        var updated = c with { ProposedActions = c.ProposedActions.Select(p => p.N == n ? next : p).ToList() };
        var bi = line.Hr is not null
            ? new Bi($"Mystery shopper {Ref(c)}: HR closed action {n} · \"{Clip(text)}\"", $"التسوق السري {Ref(c)}: أغلقت الموارد البشرية الإجراء {n} · \"{Clip(text)}\"")
            : new Bi($"Mystery shopper {Ref(c)}: action {n} marked done · \"{Clip(text)}\"", $"التسوق السري {Ref(c)}: عُلّم الإجراء {n} كمنجز · \"{Clip(text)}\"");
        return await Save(c, updated, a, bi, ct);
    }

    /// <summary>L&amp;D plans a training the owner sent to it: the date and how.</summary>
    public async Task<ServiceResult<ShopperCase>> ScheduleLdAsync(Actor? actor, string id, int n, string? date, string? note, string? by, CancellationToken ct = default)
    {
        var (c, fail) = await Load(actor, id, ct);
        if (fail is not null) return fail;
        if (actor!.Role != RoleId.Ld) return No("Only Learning and Development plans these trainings.");
        var line = c!.ProposedActions.FirstOrDefault(p => p.N == n);
        if (line is null) return ServiceResult<ShopperCase>.Fail(Failure.NotFound, "No such action on this case.");
        if (line.DeliveredBy != ShopperDelivery.Ld || line.Ld?.Status != ShopperLdStatus.Requested) return Late("This training is not waiting for L&D.");
        if (!DateOnly.TryParse(date, out _)) return Bad("Give the training date.");
        if (string.IsNullOrWhiteSpace(note)) return Bad("Say how the training is given.");
        var next = line with { Ld = new ShopperLd(ShopperLdStatus.Scheduled, date, note.Trim(), by ?? "L&D", clock.UtcNow) };
        var updated = c with { ProposedActions = c.ProposedActions.Select(p => p.N == n ? next : p).ToList() };
        return await Save(c, updated, actor, new Bi(
            $"Mystery shopper {Ref(c)}: L&D planned the training of action {n} for {date}",
            $"التسوق السري {Ref(c)}: خطط L&D لتدريب الإجراء {n} في {date}"), ct);
    }

    /// <summary>The CX manager moves the case on; closing needs every action decided and every approved one done.</summary>
    public async Task<ServiceResult<ShopperCase>> SetStatusAsync(Actor? actor, string id, ShopperCaseStatus status, CancellationToken ct = default)
    {
        var (c, fail) = await Load(actor, id, ct);
        if (fail is not null) return fail;
        if (actor!.Role != RoleId.Cxmgr) return No("Only the CX manager moves or closes a case.");
        if (c!.Status == ShopperCaseStatus.Closed) return Late("This case is closed.");
        var wf = await WorkflowAsync(ct);
        if (status == ShopperCaseStatus.Closed && !wf.ReadyToClose(c)) return Late("Every action needs a decision, and every approved one must be done, before the case closes.");
        var now = clock.UtcNow;
        var next = c with
        {
            Status = status,
            RespondedAt = status != ShopperCaseStatus.Open ? c.RespondedAt ?? now : c.RespondedAt,
            ClosedAt = status == ShopperCaseStatus.Closed ? c.ClosedAt ?? now : c.ClosedAt,
        };
        var word = status.ToString();
        var line = status == ShopperCaseStatus.Closed
            ? new Bi($"Mystery shopper {Ref(c)}: case closed", $"التسوق السري {Ref(c)}: أُغلقت الحالة")
            : new Bi($"Mystery shopper {Ref(c)}: status set to {word}", $"التسوق السري {Ref(c)}: الحالة صارت {word}");
        return await Save(c, next, actor, line, ct);
    }

    // ---- 30 Nov: opening the case from the visit, and the actions while the case is with the CX side ----

    private static string OwnerTitle(RoleId r) => r switch { RoleId.Teamlead => "Team leader", RoleId.Aslead => "After-Sales lead", _ => "Environment manager" };

    private static Bi ChannelLabel(MsChannel c) => c switch
    {
        MsChannel.Branch => new("Branch visit", "زيارة فرع"), MsChannel.Viewing => new("Viewing", "معاينة"), MsChannel.Phone => new("Phone call", "مكالمة هاتفية"),
        MsChannel.Email => new("Email", "بريد إلكتروني"), MsChannel.App => new("App", "التطبيق"), _ => new("Website or WhatsApp", "الموقع أو واتساب"),
    };

    private static Bi Both(string? en, string? ar)
    {
        var e = en?.Trim() ?? ""; var a = ar?.Trim() ?? "";
        return new Bi(e.Length > 0 ? e : a, a.Length > 0 ? a : e);
    }

    /// <summary>
    /// A submitted visit with a critical failure opens one case (spec section 5): its place from the visit, the owner and the critical clocks
    /// from the workflow, the failed items as evidence. The actions are drafted by the AI agent or left to the CX team (actionsProposedBy);
    /// either way the case stays with the CX side until its actions are checked. One case per visit: a replay opens nothing. Medium and low
    /// visits open no case. A visit with no environment (an old row not fixed yet) opens no case and is logged for the CX manager.
    /// </summary>
    public async Task<ShopperCase?> OpenFromVisitAsync(ShopperVisitInput v, CancellationToken ct = default)
    {
        var a = v.Assignment;
        if (a.Severity != "critical" && !a.CriticalFailure) return null;
        var id = "sc-" + a.Id;
        if (await store.GetAsync(id, ct) is not null || (await store.ListAsync(ct)).Any(c => c.AssignmentId == a.Id)) return null;
        if (string.IsNullOrEmpty(a.EnvId) || !Enum.TryParse<EnvId>(a.EnvId, true, out var env) || !MsBranches.Envs.Contains(a.EnvId))
        {
            await audit.RecordSystemAsync("mystery-shopper", AuditKind.Action, new Bi(
                $"Mystery shopper: a critical visit ({a.Id}) has no environment, so no case was opened. Set the visit's place.",
                $"التسوق السري: زيارة حرجة ({a.Id}) بلا بيئة، فلم تُفتح حالة. حدّد مكان الزيارة."), CasesPath, ct);
            return null;
        }
        var product = Enum.TryParse<ProductId>(a.Product, true, out var p) && a.Product.Length > 0 ? p : v.Checklist.Product;
        var wf = await WorkflowAsync(ct);
        var qs = v.Checklist.Questions.OrderBy(q => q.Position).ToList();
        var visible = MsDynamic.Visible(qs, v.Answers);
        var items = new List<ShopperVisitItem>();
        var failed = new List<MsQuestion>();
        foreach (var q in visible)
        {
            if (MsDynamic.Passed(q, v.Answers) is not { } pass) continue;
            items.Add(new ShopperVisitItem(Both(q.TextEn, q.TextAr), pass));
            if (!pass) failed.Add(q);
        }
        // the critical failures first: they are why the case is open
        var crit = v.Result.CriticalQuestionIds.ToHashSet();
        failed = failed.OrderByDescending(q => crit.Contains(q.Id!)).ThenBy(q => q.Position).ToList();
        var notes = string.Join(" · ", visible.Where(q => q.Type == MsQuestionType.Text && q.Id is not null && v.Answers.TryGetValue(q.Id, out var t) && t.ValueKind == JsonValueKind.String)
            .Select(q => v.Answers[q.Id!].GetString()!.Trim()).Where(t => t.Length > 0));
        var channel = ChannelLabel(v.Checklist.Channel);
        var now = clock.UtcNow;
        var visit = new ShopperVisit((a.SubmittedAt ?? now).ToString("yyyy-MM-dd"), v.BranchName ?? channel, channel, new Bi("", ""),
            v.Scenario is null ? new Bi("", "") : Both(v.Scenario.TitleEn, v.Scenario.TitleAr), new Bi(notes, notes), items, []);
        // the category groups cases for the AI insights: the standard of the first failed item, else the channel [Proposed]
        var category = failed.Select(q => q.StandardId).FirstOrDefault(sid => !string.IsNullOrWhiteSpace(sid)) ?? $"ms_{v.Checklist.Channel.ToString().ToLowerInvariant()}";
        var byAgent = wf.ActionsProposedBy != "cx_team";
        var actions = byAgent
            ? (await _drafter.DraftAsync(new ShopperDraftInput(v.Checklist, failed, crit, product, env), ct)).Select((x, i) => x with { N = i + 1, Decision = ShopperDecision.Pending, ProposedBy = "agent" }).ToList()
            : new List<ShopperAction>();
        var owner = wf.OwnerOf(env);
        var c = new ShopperCase(id, Severity.Critical, a.Id, product, MsBranches.EnvName(a.EnvId), env, now,
            now.AddDays(wf.CriticalRespondDays), now.AddDays(wf.CriticalResolveDays), ShopperCaseStatus.Open, actions, category, v.Result.Score ?? 0,
            OwnerTitle(owner), false, Visit: visit, ActionsProposedBy: byAgent ? "agent" : "cx_team", ActionsReady: false);
        if (await store.ImportAsync([c], ct) == 0) return null; // opened at the same moment by a replay
        var whereEn = v.BranchName is { } bn ? $"{MsBranches.EnvName(a.EnvId)} · {(bn.En.Length > 0 ? bn.En : bn.Ar)}" : MsBranches.EnvName(a.EnvId);
        var whereAr = v.BranchName is { } bn2 ? $"{MsBranches.EnvNameBi(a.EnvId).Ar} · {(bn2.Ar.Length > 0 ? bn2.Ar : bn2.En)}" : MsBranches.EnvNameBi(a.EnvId).Ar;
        await audit.RecordSystemAsync("mystery-shopper", AuditKind.Action, new Bi(
            $"Mystery shopper {Ref(c)}: case opened from a critical visit ({whereEn}) · " + (byAgent ? $"{actions.Count} action(s) drafted by the AI agent, for the CX team to check" : "the CX team writes the actions"),
            $"التسوق السري {Ref(c)}: فُتحت حالة من زيارة حرجة ({whereAr}) · " + (byAgent ? $"{actions.Count} من الإجراءات صاغها وكيل الذكاء الاصطناعي لمراجعة فريق CX" : "يكتب فريق CX الإجراءات")), CasesPath, ct);
        return c;
    }

    private static bool CxSide(Actor a) => a.Role is RoleId.Cxmgr or RoleId.Cxteam;
    private static string Title(Actor a) => a.Role == RoleId.Cxmgr ? "CX manager" : "CX team";

    private async Task<(ShopperCase? Case, ServiceResult<ShopperCase>? Fail)> WithCxAsync(Actor? actor, string id, CancellationToken ct)
    {
        var (c, fail) = await Load(actor, id, ct);
        if (fail is not null) return (null, fail);
        if (!CxSide(actor!)) return (null, No("Only the CX side changes the proposed actions."));
        var wf = await WorkflowAsync(ct);
        if (!wf.WithCx(c!)) return (null, Late("This case is with its owner; the proposed actions can no longer change."));
        return (c, null);
    }

    private static string? CheckAction(ShopperActionInput x, bool partial)
    {
        if (!partial && x.Kind is null) return "Choose the kind of action.";
        if (x.Text is { } t && t.En.Trim().Length == 0 && t.Ar.Trim().Length == 0) return "The action needs its text.";
        if (!partial && x.Text is null) return "The action needs its text.";
        if ((x.Text?.En.Length ?? 0) > 2000 || (x.Text?.Ar.Length ?? 0) > 2000 || (x.Why?.En.Length ?? 0) > 2000 || (x.Why?.Ar.Length ?? 0) > 2000) return "Keep the text under 2,000 characters.";
        return null;
    }

    /// <summary>The CX side adds an action while the case is still with it (the CX team's own action, in either mode).</summary>
    public async Task<ServiceResult<ShopperCase>> AddActionAsync(Actor? actor, string id, ShopperActionInput x, CancellationToken ct = default)
    {
        var (c, fail) = await WithCxAsync(actor, id, ct);
        if (fail is not null) return fail;
        if (CheckAction(x, false) is { } why) return Bad(why);
        if (c!.ProposedActions.Count >= 20) return Bad("A case has at most 20 actions.");
        var n = c.ProposedActions.Count == 0 ? 1 : c.ProposedActions.Max(p => p.N) + 1;
        var line = new ShopperAction(n, Both(x.Text!.En, x.Text.Ar), ShopperDecision.Pending, x.Kind, x.Why is null ? null : Both(x.Why.En, x.Why.Ar), ProposedBy: "cx_team");
        return await Save(c, c with { ProposedActions = [.. c.ProposedActions, line] }, actor!, new Bi(
            $"Mystery shopper {Ref(c)}: {Title(actor!)} added action {n} · \"{Clip(line.Text.En)}\"",
            $"التسوق السري {Ref(c)}: أضاف {(actor!.Role == RoleId.Cxmgr ? "مدير CX" : "فريق CX")} الإجراء {n} · \"{Clip(line.Text.Ar)}\""), ct);
    }

    /// <summary>The CX side edits a proposed action (its text, kind or why) before the case reaches its owner; the edit is marked and logged.</summary>
    public async Task<ServiceResult<ShopperCase>> EditActionAsync(Actor? actor, string id, int n, ShopperActionInput x, CancellationToken ct = default)
    {
        var (c, fail) = await WithCxAsync(actor, id, ct);
        if (fail is not null) return fail;
        var line = c!.ProposedActions.FirstOrDefault(p => p.N == n);
        if (line is null) return ServiceResult<ShopperCase>.Fail(Failure.NotFound, "No such action on this case.");
        if (line.Decision != ShopperDecision.Pending) return Late("This action was already decided.");
        if (CheckAction(x, true) is { } why) return Bad(why);
        var next = line with
        {
            Text = x.Text is null ? line.Text : Both(x.Text.En, x.Text.Ar),
            Kind = x.Kind ?? line.Kind,
            Why = x.Why is null ? line.Why : Both(x.Why.En, x.Why.Ar),
            EditedBy = Title(actor!),
        };
        return await Save(c, c with { ProposedActions = c.ProposedActions.Select(p => p.N == n ? next : p).ToList() }, actor!, new Bi(
            $"Mystery shopper {Ref(c)}: {Title(actor!)} edited action {n} · \"{Clip(next.Text.En)}\"",
            $"التسوق السري {Ref(c)}: عدّل {(actor!.Role == RoleId.Cxmgr ? "مدير CX" : "فريق CX")} الإجراء {n} · \"{Clip(next.Text.Ar)}\""), ct);
    }

    /// <summary>The CX side removes an action not yet decided, while the case is still with it.</summary>
    public async Task<ServiceResult<ShopperCase>> RemoveActionAsync(Actor? actor, string id, int n, CancellationToken ct = default)
    {
        var (c, fail) = await WithCxAsync(actor, id, ct);
        if (fail is not null) return fail;
        var line = c!.ProposedActions.FirstOrDefault(p => p.N == n);
        if (line is null) return ServiceResult<ShopperCase>.Fail(Failure.NotFound, "No such action on this case.");
        if (line.Decision != ShopperDecision.Pending) return Late("This action was already decided.");
        return await Save(c, c with { ProposedActions = c.ProposedActions.Where(p => p.N != n).ToList() }, actor!, new Bi(
            $"Mystery shopper {Ref(c)}: {Title(actor!)} removed action {n} · \"{Clip(line.Text.En)}\"",
            $"التسوق السري {Ref(c)}: حذف {(actor!.Role == RoleId.Cxmgr ? "مدير CX" : "فريق CX")} الإجراء {n} · \"{Clip(line.Text.Ar)}\""), ct);
    }

    /// <summary>
    /// When the CX manager's review is switched off, a CX team member still confirms the actions before the owner sees the case [Proposed].
    /// With the review on, the CX manager's approval is the check (see <see cref="ReviewAsync"/>).
    /// </summary>
    public async Task<ServiceResult<ShopperCase>> ConfirmActionsAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        var (c, fail) = await WithCxAsync(actor, id, ct);
        if (fail is not null) return fail;
        var wf = await WorkflowAsync(ct);
        if (wf.CxReviewRequired) return Late("The CX manager's review checks the actions; use the review.");
        if (c!.ActionsReady != false) return Late("The actions of this case are already checked.");
        if (c.ProposedActions.Count == 0) return Bad("Add at least one action first.");
        var now = clock.UtcNow;
        return await Save(c, c with { ActionsReady = true, RespondedAt = c.RespondedAt ?? now }, actor!, new Bi(
            $"Mystery shopper {Ref(c)}: {Title(actor!)} checked the {c.ProposedActions.Count} action(s), sent to the owner",
            $"التسوق السري {Ref(c)}: راجع {(actor!.Role == RoleId.Cxmgr ? "مدير CX" : "فريق CX")} {c.ProposedActions.Count} من الإجراءات وأُرسلت للمالك"), ct);
    }

    /// <summary>One-time move of the cases the screens kept as a collection (ids and history kept). CX manager or Super admin, empty store only [Proposed].</summary>
    public async Task<ServiceResult<int>> ImportAsync(Actor? actor, IReadOnlyList<ShopperCase> cases, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<int>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (actor.Role is not (RoleId.Cxmgr or RoleId.Admin)) return ServiceResult<int>.Fail(Failure.Forbidden, "Only the CX manager or the Super admin moves the cases.");
        if ((await store.ListAsync(ct)).Count > 0) return ServiceResult<int>.Fail(Failure.Conflict, "The cases are already on the server.");
        if (cases.Any(c => string.IsNullOrWhiteSpace(c.Id)) || cases.Select(c => c.Id).Distinct().Count() != cases.Count)
            return ServiceResult<int>.Fail(Failure.Invalid, "Every case needs its own id.");
        var n = await store.ImportAsync(cases.Select(c => c with { Rev = 0 }).ToList(), ct);
        await audit.RecordAsync(actor, AuditKind.Action, new Bi($"Moved {n} mystery shopper cases to the server", $"نُقلت {n} من حالات التسوق السري إلى الخادم"), CasesPath, ct);
        return ServiceResult<int>.Ok(n);
    }
}

/// <summary>
/// 29 Nov: mystery shopper cases in My inbox, on the server (port of src/data/shopperInbox.ts): the CX manager checks the evidence, chases
/// approved actions not done N days after their date, and closes; the owner decides and marks done; L&amp;D plans and marks its trainings;
/// the HR officer works the HR referrals.
/// </summary>
public sealed class ShopperCaseInboxSource(IShopperCaseStore store, ShopperCaseService service) : IInboxSource
{
    private static readonly IReadOnlyDictionary<string, Bi> Category = new Dictionary<string, Bi>
    {
        ["greeting"] = new("Greeting", "الاستقبال والترحيب"), ["needs_discovery"] = new("Needs discovery", "اكتشاف الاحتياجات"),
        ["pricing_disclosure"] = new("Pricing disclosure", "الإفصاح عن الأسعار"), ["handover_process"] = new("Handover process", "عملية التسليم"),
        ["follow_up_commitment"] = new("Follow-up commitment", "الالتزام بالمتابعة"),
    };
    private static Bi Cat(string c) => Category.TryGetValue(c, out var b) ? b : new Bi(c.Replace('_', ' '), c.Replace('_', ' '));
    private static int? DaysTo(DateTimeOffset? at, DateTimeOffset now) => at is null ? null : (int)Math.Ceiling((at.Value - now).TotalDays);
    private static DateTimeOffset? Day(string? d) => DateOnly.TryParse(d, out var x) ? new DateTimeOffset(x.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;
    private static string Owner(RoleId r) => r switch { RoleId.Teamlead => "team leader", RoleId.Aslead => "After-Sales lead", _ => "environment manager" };

    public async Task<IReadOnlyList<InboxItem>> ItemsAsync(Actor actor, DateTimeOffset now, CancellationToken ct = default)
    {
        var wf = await service.WorkflowAsync(ct);
        var listed = await service.ListAsync(actor, ct);
        if (!listed.IsOk) return [];
        var o = new List<InboxItem>();
        foreach (var c in listed.Value!)
        {
            if (c.Status == ShopperCaseStatus.Closed) continue;
            var cat = Cat(c.Category);
            var where = c.Environment;
            var prio = c.Severity == Severity.Critical ? 2 : 1;
            var crit = c.Severity == Severity.Critical;
            var approved = c.ProposedActions.Where(p => p.Decision is ShopperDecision.Confirmed or ShopperDecision.Modified && p.DoneAt is null).ToList();
            var toDo = approved.Where(p => p.DeliveredBy != ShopperDelivery.Ld && p.Hr is null).ToList();
            var ownerName = Owner(wf.OwnerOf(c));
            // 30 Nov: with the CX manager's review switched off, the CX side still checks the actions of a case a visit opened
            if (actor.Role is RoleId.Cxmgr or RoleId.Cxteam && !wf.CxReviewRequired && c.Status == ShopperCaseStatus.Open && c.ActionsReady == false)
            {
                o.Add(new InboxItem($"shopper:actions:{c.Id}", InboxKind.Approve,
                    new Bi($"Mystery shopper: check the proposed actions, then send to the owner · {cat.En} · {where} ({c.VisitScorePct}%)",
                           $"التسوق السري: راجع الإجراءات المقترحة ثم أرسلها للمالك · {cat.Ar} · {where} ({c.VisitScorePct}%)"),
                    DaysTo(c.RespondDueAt, now), DayUnit.D, new Bi("CX team, then the owner", "فريق CX ثم المالك"), prio, $"/settings/mystery-shopper?tab=cases&case={c.Id}", crit));
                continue;
            }
            switch (actor.Role)
            {
                case RoleId.Cxmgr:
                    if (wf.AwaitingCxReview(c) && c.CxReview?.Returned != true)
                        o.Add(new InboxItem($"shopper:review:{c.Id}", InboxKind.Approve, new Bi($"Mystery shopper: check the evidence · {cat.En} · {where} ({c.VisitScorePct}%)", $"التسوق السري: تحقق من الأدلة · {cat.Ar} · {where} ({c.VisitScorePct}%)"),
                            DaysTo(c.RespondDueAt, now), DayUnit.D, new Bi("CX manager, then the owner", "مدير CX ثم المالك"), prio, $"/settings/mystery-shopper?tab=cases&case={c.Id}", crit));
                    else if (wf.ReadyToClose(c))
                        o.Add(new InboxItem($"shopper:close:{c.Id}", InboxKind.Verify, new Bi($"Mystery shopper: every action is done, close the case · {cat.En} · {where}", $"التسوق السري: كل الإجراءات نُفذت، أغلق الحالة · {cat.Ar} · {where}"),
                            DaysTo(c.ResolveDueAt, now), DayUnit.D, new Bi($"{where} {ownerName}", $"{where}"), 1, $"/settings/mystery-shopper?tab=cases&case={c.Id}"));
                    else
                    {
                        var late = approved.Where(p => Day(p.Ld?.Date ?? p.PlannedFor) is { } d && now - d > TimeSpan.FromDays(wf.EscalateAfterDays)).ToList();
                        if (late.Count > 0)
                            o.Add(new InboxItem($"shopper:late:{c.Id}", InboxKind.Verify, new Bi($"Mystery shopper: {late.Count} approved action(s) not marked done {wf.EscalateAfterDays}+ days after the date · {cat.En} · {where}",
                                $"التسوق السري: {late.Count} من الإجراءات المعتمدة لم تُعلَّم كمنجزة بعد {wf.EscalateAfterDays} أيام من موعدها · {cat.Ar} · {where}"),
                                DaysTo(Day(late[0].PlannedFor), now), DayUnit.D, new Bi($"{where} {ownerName}", where), 2, $"/settings/mystery-shopper?tab=cases&case={c.Id}"));
                    }
                    break;
                case RoleId.Ld:
                    foreach (var p in c.ProposedActions.Where(p => p.DeliveredBy == ShopperDelivery.Ld && p.Ld is { Status: not ShopperLdStatus.Done }))
                    {
                        var planned = p.Ld!.Status == ShopperLdStatus.Scheduled;
                        o.Add(new InboxItem($"shopper:ld:{c.Id}:{p.N}", planned ? InboxKind.Do : InboxKind.Approve,
                            planned ? new Bi($"Mystery shopper training: mark done when it happens · {cat.En} · {where}", $"تدريب التسوق السري: علّم كمنجز عند التنفيذ · {cat.Ar} · {where}")
                                    : new Bi($"Mystery shopper training to plan · {cat.En} · {where}", $"تدريب من التسوق السري للتخطيط · {cat.Ar} · {where}"),
                            DaysTo(Day(planned ? p.Ld.Date : p.PlannedFor), now), DayUnit.D, new Bi($"Approved by the CX manager and the {where} {ownerName}", $"اعتمده مدير CX والمالك في {where}"), prio, $"/actions/shopper-cases?case={c.Id}"));
                    }
                    break;
                case RoleId.Hrofficer:
                    foreach (var p in c.ProposedActions.Where(p => p.Hr is { Status: ShopperHrStatus.Referred }))
                        o.Add(new InboxItem($"shopper:hr:{c.Id}:{p.N}", InboxKind.Do, new Bi($"HR referral from a mystery shopper visit: review, act, and mark done · {cat.En} · {where}", $"إحالة للموارد البشرية من زيارة تسوق سري: راجع ونفّذ وعلّم كمنجز · {cat.Ar} · {where}"),
                            DaysTo(c.ResolveDueAt, now), DayUnit.D, new Bi($"Referred by the {where} {ownerName}", $"أحالها المالك في {where}"), prio, $"/actions/shopper-cases?case={c.Id}", crit));
                    break;
                default:
                    if (actor.Role != wf.OwnerOf(c) || (actor.Role == RoleId.Envmgmt && actor.Env is { } e && e != c.EnvId) || !wf.WithOwner(c)) break;
                    var pending = c.ProposedActions.Count(p => p.Decision == ShopperDecision.Pending);
                    if (pending > 0)
                        o.Add(new InboxItem($"shopper:decide:{c.Id}", InboxKind.Approve, new Bi($"Mystery shopper: decide {pending} proposed action(s) · {cat.En} ({c.VisitScorePct}%)", $"التسوق السري: قرّر {pending} من الإجراءات المقترحة · {cat.Ar} ({c.VisitScorePct}%)"),
                            DaysTo(c.ResolveDueAt, now), DayUnit.D, wf.CxReviewRequired ? new Bi("Checked by the CX manager", "تحقق منها مدير CX") : null, prio, $"/actions/shopper-cases?case={c.Id}", crit));
                    else if (toDo.Count > 0)
                    {
                        var left = DaysTo(toDo.Select(p => Day(p.PlannedFor)).Where(d => d is not null).OrderBy(d => d).FirstOrDefault(), now);
                        o.Add(new InboxItem($"shopper:done:{c.Id}", InboxKind.Do, new Bi($"Mystery shopper: mark done when it happens ({toDo.Count}) · {cat.En}", $"التسوق السري: علّم كمنجز عند التنفيذ ({toDo.Count}) · {cat.Ar}"),
                            left, DayUnit.D, new Bi("You", "أنت"), left is { } l && l <= wf.RemindBeforeDays ? 2 : 1, $"/actions/shopper-cases?case={c.Id}"));
                    }
                    break;
            }
        }
        return o;
    }
}

/// <summary>What a submitted visit gives the case service to open a case.</summary>
public sealed record ShopperVisitInput(MsAssignment Assignment, MsChecklist Checklist, MsScenario? Scenario, IReadOnlyDictionary<string, JsonElement> Answers, MsScoreResult Result, Bi? BranchName);

/// <summary>An action the CX side adds or edits: { kind, text { en, ar }, why? }. On an edit every field is optional.</summary>
public sealed record ShopperActionInput(ShopperActionKind? Kind, Bi? Text, Bi? Why);

/// <summary>The failed items of a visit, critical first, for the agent that drafts the actions.</summary>
public sealed record ShopperDraftInput(MsChecklist Checklist, IReadOnlyList<MsQuestion> Failed, IReadOnlySet<string> CriticalIds, ProductId Product, EnvId Env);

/// <summary>
/// 30 Nov (owner): the AI agent drafts a case's actions from the failed items (kind, text, why); the CX team checks and edits them before the
/// case reaches its owner, and the owner decides each one. The AI team plugs its agent in here.
/// </summary>
public interface IShopperActionDrafter
{
    Task<IReadOnlyList<ShopperAction>> DraftAsync(ShopperDraftInput input, CancellationToken ct = default);
}

/// <summary>
/// Stand-in until the AI agent is connected [Proposed]: one action per failed item (at most five, critical first). A failed critical item
/// proposes a training, any other failed item a coaching session. The CX team rewrites them during the review as needed.
/// </summary>
public sealed class RuleShopperActionDrafter : IShopperActionDrafter
{
    public Task<IReadOnlyList<ShopperAction>> DraftAsync(ShopperDraftInput input, CancellationToken ct = default)
    {
        var list = new List<ShopperAction>();
        foreach (var q in input.Failed.Take(5))
        {
            var en = (q.TextEn ?? "").Trim(); var ar = (q.TextAr ?? "").Trim();
            if (en.Length == 0) en = ar; if (ar.Length == 0) ar = en;
            var critical = input.CriticalIds.Contains(q.Id!);
            var kind = critical ? ShopperActionKind.Training : ShopperActionKind.Coaching;
            list.Add(new ShopperAction(list.Count + 1,
                critical ? new Bi($"Training on: {en}", $"تدريب على: {ar}") : new Bi($"Coaching session on: {en}", $"جلسة توجيه حول: {ar}"),
                ShopperDecision.Pending, kind,
                critical ? new Bi($"Critical item failed in the visit: {en}", $"فشل بند حرج في الزيارة: {ar}") : new Bi($"Item failed in the visit: {en}", $"فشل بند في الزيارة: {ar}")));
        }
        return Task.FromResult<IReadOnlyList<ShopperAction>>(list);
    }
}
