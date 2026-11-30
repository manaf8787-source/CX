using System.Text.Json;
using PsiCx.Domain;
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

/// <summary>What the CX manager set on the Mystery shopper workflow page (collection store-shopperworkflow), read by the server.</summary>
public sealed record ShopperWorkflow(bool CxReviewRequired, IReadOnlyDictionary<EnvId, RoleId> OwnerByEnv, bool CommentOnApprove, int EscalateAfterDays = 3, int RemindBeforeDays = 1)
{
    public static readonly ShopperWorkflow Default = new(true, new Dictionary<EnvId, RoleId>(), true);
    public RoleId OwnerOf(ShopperCase c) => OwnerByEnv.TryGetValue(c.EnvId, out var r) ? r : RoleId.Envmgmt;
    public bool WithOwner(ShopperCase c) => c.Status == ShopperCaseStatus.OwnerDecision || (!CxReviewRequired && c.Status == ShopperCaseStatus.Open);
    public bool AwaitingCxReview(ShopperCase c) => CxReviewRequired && c.Status == ShopperCaseStatus.Open;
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
public sealed class ShopperCaseService(IShopperCaseStore store, ICollectionStore collections, AuditService audit, IClock clock, ISettingsStore? settings = null)
{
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
        static int Int(JsonElement o, string n, int d) => o.TryGetProperty(n, out var v) && v.TryGetInt32(out var x) && x is >= 0 and <= 60 ? x : d;
        return new ShopperWorkflow(review, owners, comment, Int(c, "escalateAfterDays", 3), Int(c, "remindBeforeDays", 1));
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
        RoleId.Envmgmt => (a.Env is null || a.Env == c.EnvId) && !wf.AwaitingCxReview(c),
        RoleId.Teamlead or RoleId.Aslead => !wf.AwaitingCxReview(c),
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
        var now = clock.UtcNow;
        var next = c with
        {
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
