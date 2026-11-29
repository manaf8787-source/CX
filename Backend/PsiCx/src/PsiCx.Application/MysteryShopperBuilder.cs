using System.Security.Cryptography;
using System.Text.Json;
using PsiCx.Domain;
using PsiCx.Rules;
using PsiCx.Rules.Access;

namespace PsiCx.Application;

public interface IMsChecklistStore
{
    Task<MsChecklist?> GetAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<MsChecklist>> ListAsync(CancellationToken ct = default);
    Task AddAsync(MsChecklist c, CancellationToken ct = default);
    Task UpdateAsync(IReadOnlyList<MsChecklist> changed, CancellationToken ct = default);
    Task RemoveAsync(string id, CancellationToken ct = default);
}

public interface IMsScenarioStore
{
    Task<MsScenario?> GetAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<MsScenario>> ListAsync(CancellationToken ct = default);
    Task AddAsync(MsScenario s, CancellationToken ct = default);
    Task UpdateAsync(MsScenario s, CancellationToken ct = default);
}

public interface IMsAssignmentStore
{
    Task<MsAssignment?> GetAsync(string id, CancellationToken ct = default);
    Task<MsAssignment?> GetByTokenHashAsync(string hash, CancellationToken ct = default);
    Task<IReadOnlyList<MsAssignment>> ListAsync(CancellationToken ct = default);
    Task AddAsync(MsAssignment a, CancellationToken ct = default);
    Task UpdateAsync(MsAssignment a, CancellationToken ct = default);
    Task<IReadOnlyList<MsAnswer>> AnswersAsync(string assignmentId, CancellationToken ct = default);
    /// <summary>Replaces the stored answers of one assignment.</summary>
    Task ReplaceAnswersAsync(string assignmentId, IReadOnlyList<MsAnswer> answers, CancellationToken ct = default);
}

/// <summary>The checklists that came with the portal. They live in the front end until the visit workflow is built; the real source replaces the empty one.</summary>
public interface IMsBuiltinSource
{
    Task<MsChecklistInput?> GetAsync(string id, CancellationToken ct = default);
}

public sealed class NoBuiltinChecklists : IMsBuiltinSource
{
    public Task<MsChecklistInput?> GetAsync(string id, CancellationToken ct = default) => Task.FromResult<MsChecklistInput?>(null);
}

/// <summary>The per-person access rule on the API: every Mystery shopper endpoint asks it (29 Nov).</summary>
public sealed class MsAccessGate(IUserStore users)
{
    public async Task<bool> HasAsync(Actor actor, CancellationToken ct = default)
    {
        var u = await users.GetAsync(actor.UserId, ct);
        // a signed-in person who is not in the directory yet is judged by the role alone
        return MsDynamic.HasAccess(actor.Role, u?.MsAccess ?? null, u?.Status == UserStatus.Disabled);
    }

    /// <summary>The CX side: not a shopper, and with access. 401 without a person, 403 without access.</summary>
    public async Task<ServiceResult<Actor>> CxSideAsync(Actor? actor, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<Actor>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (actor.Role == RoleId.Shopper || !await HasAsync(actor, ct)) return ServiceResult<Actor>.Fail(Failure.Forbidden, "Mystery shopper is not open to you.");
        return ServiceResult<Actor>.Ok(actor);
    }
}

public sealed record MsDetail(MsChecklist Checklist);

/// <summary>
/// Checklists built in the portal (29 Nov): drafts by the CX team, approval by the CX manager, a new version for every edit of a published one.
/// Only one version per family is published; a published or retired version is never edited, so past visits keep what they were sent with.
/// </summary>
public sealed class MsChecklistService(IMsChecklistStore store, IMsBuiltinSource builtin, MsAccessGate gate, AuditService audit, IClock clock)
{
    public const string Path = "/settings/mystery-shopper";
    private static readonly SemaphoreSlim Lock = new(1, 1);

    private static ServiceResult<T> Invalid<T>(string m) => ServiceResult<T>.Fail(Failure.Invalid, m);
    private static string NewId() => "ck-" + Guid.NewGuid().ToString("N")[..12];

    /// <summary>29 Nov: the screen may give the id it already shows (a draft made and published in one click). Letters, digits and dashes only.</summary>
    internal static bool IdOk(string? id) => id is not null && System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9-]{3,80}$");

    private static IReadOnlyList<MsQuestion> Normalise(IReadOnlyList<MsQuestion>? qs) =>
        (qs ?? []).Select((q, i) => q with
        {
            Position = i + 1,
            Id = string.IsNullOrWhiteSpace(q.Id) ? $"q{i + 1}" : q.Id.Trim(),
            TextEn = q.TextEn?.Trim() ?? "", TextAr = q.TextAr?.Trim() ?? "",
            // a text or file question is never scored
            Weight = MsDynamic.Scorable(q.Type) ? q.Weight : 0,
            Critical = MsDynamic.Scorable(q.Type) && q.Critical,
            Options = MsDynamic.HasOptions(q.Type) ? q.Options?.Select(o => o with { LabelEn = o.LabelEn?.Trim() ?? "", LabelAr = o.LabelAr?.Trim() ?? "" }).ToList() : null,
            Accept = q.Type == MsQuestionType.File ? q.Accept : null,
        }).ToList();

    private async Task Log(Actor a, string en, string ar, CancellationToken ct) => await audit.RecordAsync(a, AuditKind.Action, new Bi(en, ar), Path, ct);

    private static string Title(MsChecklist c) => c.NameEn.Length > 0 ? c.NameEn : c.NameAr;

    public async Task<ServiceResult<MsChecklist>> CreateAsync(Actor? actor, MsChecklistInput input, CancellationToken ct = default, string? withId = null)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return ServiceResult<MsChecklist>.Fail(g.Error!.Value, g.Message!);
        if (withId is not null && !IdOk(withId)) return Invalid<MsChecklist>("A checklist id is letters, digits and dashes.");
        if (withId is not null && await store.GetAsync(withId, ct) is not null) return ServiceResult<MsChecklist>.Fail(Failure.Conflict, "A checklist with this id exists.");
        var id = withId ?? NewId();
        var c = new MsChecklist(id, id, 1, input.NameEn?.Trim() ?? "", input.NameAr?.Trim() ?? "", input.Product, input.Channel, MsStatus.Draft, actor!.UserId, clock.UtcNow, null, null, null, null, null, Normalise(input.Questions));
        await store.AddAsync(c, ct);
        await Log(actor, $"Created Mystery shopper checklist draft '{Title(c)}'", $"أنشأ مسودة قائمة المتسوق السري '{Title(c)}'", ct);
        return ServiceResult<MsChecklist>.Ok(c);
    }

    /// <summary>A draft is saved as it is. Only a draft or a checklist sent back is edited; a published one gets a new version.</summary>
    public async Task<ServiceResult<MsChecklist>> UpdateAsync(Actor? actor, string id, MsChecklistInput input, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return ServiceResult<MsChecklist>.Fail(g.Error!.Value, g.Message!);
        var c = await store.GetAsync(id, ct);
        if (c is null) return ServiceResult<MsChecklist>.Fail(Failure.NotFound, "No such checklist.");
        if (c.Status is not (MsStatus.Draft or MsStatus.SentBack)) return ServiceResult<MsChecklist>.Fail(Failure.Conflict, "Only a draft or a checklist sent back can be edited. Make a new version instead.");
        var next = c with { NameEn = input.NameEn?.Trim() ?? "", NameAr = input.NameAr?.Trim() ?? "", Product = input.Product, Channel = input.Channel, Questions = Normalise(input.Questions) };
        await store.UpdateAsync([next], ct);
        return ServiceResult<MsChecklist>.Ok(next);
    }

    /// <summary>The CX team (and anyone with access except the CX manager) sends a draft for approval. The CX manager publishes directly. [Proposed: the manager does not submit]</summary>
    public async Task<ServiceResult<MsChecklist>> SubmitAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return ServiceResult<MsChecklist>.Fail(g.Error!.Value, g.Message!);
        if (actor!.Role == RoleId.Cxmgr) return ServiceResult<MsChecklist>.Fail(Failure.Forbidden, "The CX manager publishes directly.");
        var c = await store.GetAsync(id, ct);
        if (c is null) return ServiceResult<MsChecklist>.Fail(Failure.NotFound, "No such checklist.");
        if (c.Status is not (MsStatus.Draft or MsStatus.SentBack)) return ServiceResult<MsChecklist>.Fail(Failure.Conflict, "Only a draft or a checklist sent back goes for approval.");
        var problems = MsDynamic.Validate(c.NameEn, c.NameAr, c.Questions);
        if (problems.Count > 0) return ServiceResult<MsChecklist>.Fail(Failure.Invalid, "The checklist is not ready.", problems);
        var next = c with { Status = MsStatus.Pending, SubmittedBy = actor.UserId, SubmittedAt = clock.UtcNow };
        await store.UpdateAsync([next], ct);
        await Log(actor, $"Sent Mystery shopper checklist '{Title(c)}' for approval", $"أرسل قائمة المتسوق السري '{Title(c)}' للاعتماد", ct);
        return ServiceResult<MsChecklist>.Ok(next);
    }

    /// <summary>The CX manager approves a waiting checklist or publishes a draft directly. The checklist is validated again, and the previous published version is retired.</summary>
    public async Task<ServiceResult<MsChecklist>> PublishAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return ServiceResult<MsChecklist>.Fail(g.Error!.Value, g.Message!);
        if (actor!.Role != RoleId.Cxmgr) return ServiceResult<MsChecklist>.Fail(Failure.Forbidden, "Only the CX manager publishes.");
        await Lock.WaitAsync(ct);
        try
        {
            var c = await store.GetAsync(id, ct);
            if (c is null) return ServiceResult<MsChecklist>.Fail(Failure.NotFound, "No such checklist.");
            if (c.Status is MsStatus.Published or MsStatus.Retired) return ServiceResult<MsChecklist>.Fail(Failure.Conflict, "This version is already published or retired.");
            var problems = MsDynamic.Validate(c.NameEn, c.NameAr, c.Questions);
            if (problems.Count > 0) return ServiceResult<MsChecklist>.Fail(Failure.Invalid, "The checklist is not ready to publish.", problems);
            var now = clock.UtcNow;
            var changed = new List<MsChecklist>();
            foreach (var old in (await store.ListAsync(ct)).Where(x => x.FamilyId == c.FamilyId && x.Status == MsStatus.Published))
                changed.Add(old with { Status = MsStatus.Retired });
            var published = c with { Status = MsStatus.Published, DecidedBy = actor.UserId, DecidedAt = now, Note = null };
            changed.Add(published);
            await store.UpdateAsync(changed, ct);
            await Log(actor, $"Published Mystery shopper checklist '{Title(c)}' version {c.Version}", $"نشر قائمة المتسوق السري '{Title(c)}' الإصدار {c.Version}", ct);
            return ServiceResult<MsChecklist>.Ok(published);
        }
        finally { Lock.Release(); }
    }

    public async Task<ServiceResult<MsChecklist>> SendBackAsync(Actor? actor, string id, string? note, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return ServiceResult<MsChecklist>.Fail(g.Error!.Value, g.Message!);
        if (actor!.Role != RoleId.Cxmgr) return ServiceResult<MsChecklist>.Fail(Failure.Forbidden, "Only the CX manager sends a checklist back.");
        if (string.IsNullOrWhiteSpace(note)) return Invalid<MsChecklist>("Say what to change: a note is required.");
        if (note.Trim().Length > 1000) return Invalid<MsChecklist>("The note is up to 1000 characters.");
        var c = await store.GetAsync(id, ct);
        if (c is null) return ServiceResult<MsChecklist>.Fail(Failure.NotFound, "No such checklist.");
        if (c.Status != MsStatus.Pending) return ServiceResult<MsChecklist>.Fail(Failure.Conflict, "Only a checklist waiting for approval is sent back.");
        var next = c with { Status = MsStatus.SentBack, DecidedBy = actor.UserId, DecidedAt = clock.UtcNow, Note = note.Trim() };
        await store.UpdateAsync([next], ct);
        await Log(actor, $"Sent Mystery shopper checklist '{Title(c)}' back with a note", $"أعاد قائمة المتسوق السري '{Title(c)}' مع ملاحظة", ct);
        return ServiceResult<MsChecklist>.Ok(next);
    }

    /// <summary>Editing a published checklist: a new draft with the next version number. One open edit per checklist. [Proposed]</summary>
    public async Task<ServiceResult<MsChecklist>> NewVersionAsync(Actor? actor, string id, CancellationToken ct = default, string? withId = null)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return ServiceResult<MsChecklist>.Fail(g.Error!.Value, g.Message!);
        if (withId is not null && !IdOk(withId)) return Invalid<MsChecklist>("A checklist id is letters, digits and dashes.");
        if (withId is not null && await store.GetAsync(withId, ct) is not null) return ServiceResult<MsChecklist>.Fail(Failure.Conflict, "A checklist with this id exists.");
        await Lock.WaitAsync(ct);
        try
        {
            var c = await store.GetAsync(id, ct);
            if (c is null) return ServiceResult<MsChecklist>.Fail(Failure.NotFound, "No such checklist.");
            if (c.Status != MsStatus.Published) return ServiceResult<MsChecklist>.Fail(Failure.Conflict, "A new version starts from the published one.");
            var family = (await store.ListAsync(ct)).Where(x => x.FamilyId == c.FamilyId).ToList();
            if (family.Any(x => x.Status is MsStatus.Draft or MsStatus.Pending or MsStatus.SentBack))
                return ServiceResult<MsChecklist>.Fail(Failure.Conflict, "A newer version is already being prepared.");
            var next = c with
            {
                Id = withId ?? NewId(), Version = family.Max(x => x.Version) + 1, Status = MsStatus.Draft, CreatedBy = actor!.UserId, CreatedAt = clock.UtcNow,
                SubmittedBy = null, SubmittedAt = null, DecidedBy = null, DecidedAt = null, Note = null,
            };
            await store.AddAsync(next, ct);
            await Log(actor, $"Started version {next.Version} of Mystery shopper checklist '{Title(c)}'", $"بدأ الإصدار {next.Version} من قائمة المتسوق السري '{Title(c)}'", ct);
            return ServiceResult<MsChecklist>.Ok(next);
        }
        finally { Lock.Release(); }
    }

    /// <summary>29 Nov: a draft or a checklist sent back can be deleted (by whoever has access; a published or waiting one cannot).</summary>
    public async Task<ServiceResult<bool>> DeleteDraftAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return ServiceResult<bool>.Fail(g.Error!.Value, g.Message!);
        var c = await store.GetAsync(id, ct);
        if (c is null) return ServiceResult<bool>.Fail(Failure.NotFound, "No such checklist.");
        if (c.Status is not (MsStatus.Draft or MsStatus.SentBack)) return ServiceResult<bool>.Fail(Failure.Conflict, "Only a draft or a checklist sent back can be deleted.");
        await store.RemoveAsync(id, ct);
        await Log(actor!, $"Deleted Mystery shopper checklist draft '{Title(c)}'", $"حذف مسودة قائمة المتسوق السري '{Title(c)}'", ct);
        return ServiceResult<bool>.Ok(true);
    }

    /// <summary>A copy of a built-in or built checklist, as a new draft of its own.</summary>
    public async Task<ServiceResult<MsChecklist>> CopyFromAsync(Actor? actor, string sourceId, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return ServiceResult<MsChecklist>.Fail(g.Error!.Value, g.Message!);
        MsChecklistInput? input = null;
        if (await store.GetAsync(sourceId, ct) is { } c) input = new MsChecklistInput(c.NameEn, c.NameAr, c.Product, c.Channel, c.Questions);
        else input = await builtin.GetAsync(sourceId, ct);
        if (input is null) return ServiceResult<MsChecklist>.Fail(Failure.NotFound, "No such checklist to copy.");
        return await CreateAsync(actor, input, ct);
    }

    public async Task<ServiceResult<IReadOnlyList<MsChecklist>>> ListAsync(Actor? actor, MsStatus? status, string? familyId, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return ServiceResult<IReadOnlyList<MsChecklist>>.Fail(g.Error!.Value, g.Message!);
        var all = (await store.ListAsync(ct)).Where(c => (status is null || c.Status == status) && (familyId is null || c.FamilyId == familyId))
            .OrderBy(c => c.FamilyId, StringComparer.Ordinal).ThenByDescending(c => c.Version).ToList();
        return ServiceResult<IReadOnlyList<MsChecklist>>.Ok(all);
    }

    public async Task<ServiceResult<MsChecklist>> GetAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return ServiceResult<MsChecklist>.Fail(g.Error!.Value, g.Message!);
        return await store.GetAsync(id, ct) is { } c ? ServiceResult<MsChecklist>.Ok(c) : ServiceResult<MsChecklist>.Fail(Failure.NotFound, "No such checklist.");
    }
}

/// <summary>Scenarios built in the portal, approved the same way. A scenario has no versions: a published one is changed by copying it.</summary>
public sealed class MsScenarioService(IMsScenarioStore store, MsAccessGate gate, AuditService audit, IClock clock)
{
    private static string NewId() => "sc-" + Guid.NewGuid().ToString("N")[..12];
    private static string Title(MsScenario s) => s.TitleEn.Length > 0 ? s.TitleEn : s.TitleAr;
    private static ServiceResult<T> Fail<T>(Failure f, string m) => ServiceResult<T>.Fail(f, m);
    private Task Log(Actor a, string en, string ar, CancellationToken ct) => audit.RecordAsync(a, AuditKind.Action, new Bi(en, ar), MsChecklistService.Path, ct);

    public static IReadOnlyList<string> Validate(MsScenario s)
    {
        var p = new List<string>();
        if (string.IsNullOrWhiteSpace(s.TitleEn) && string.IsNullOrWhiteSpace(s.TitleAr)) p.Add("The scenario needs a title.");
        if (string.IsNullOrWhiteSpace(s.TestsEn) && string.IsNullOrWhiteSpace(s.TestsAr)) p.Add("Say what the scenario tests.");
        return p;
    }

    public async Task<ServiceResult<MsScenario>> CreateAsync(Actor? actor, MsScenarioInput i, CancellationToken ct = default, string? withId = null)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return Fail<MsScenario>(g.Error!.Value, g.Message!);
        if (withId is not null && !MsChecklistService.IdOk(withId)) return Fail<MsScenario>(Failure.Invalid, "A scenario id is letters, digits and dashes.");
        if (withId is not null && await store.GetAsync(withId, ct) is not null) return Fail<MsScenario>(Failure.Conflict, "A scenario with this id exists.");
        var s = new MsScenario(withId ?? NewId(), i.TitleEn?.Trim() ?? "", i.TitleAr?.Trim() ?? "", i.TestsEn?.Trim() ?? "", i.TestsAr?.Trim() ?? "", i.Channel, MsStatus.Draft, actor!.UserId, clock.UtcNow, null, null, null, null, null);
        await store.AddAsync(s, ct);
        await Log(actor, $"Created Mystery shopper scenario draft '{Title(s)}'", $"أنشأ مسودة سيناريو المتسوق السري '{Title(s)}'", ct);
        return ServiceResult<MsScenario>.Ok(s);
    }

    public async Task<ServiceResult<MsScenario>> UpdateAsync(Actor? actor, string id, MsScenarioInput i, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return Fail<MsScenario>(g.Error!.Value, g.Message!);
        var s = await store.GetAsync(id, ct);
        if (s is null) return Fail<MsScenario>(Failure.NotFound, "No such scenario.");
        if (s.Status is not (MsStatus.Draft or MsStatus.SentBack)) return Fail<MsScenario>(Failure.Conflict, "Only a draft or a scenario sent back can be edited. Copy it instead.");
        var next = s with { TitleEn = i.TitleEn?.Trim() ?? "", TitleAr = i.TitleAr?.Trim() ?? "", TestsEn = i.TestsEn?.Trim() ?? "", TestsAr = i.TestsAr?.Trim() ?? "", Channel = i.Channel };
        await store.UpdateAsync(next, ct);
        return ServiceResult<MsScenario>.Ok(next);
    }

    public async Task<ServiceResult<MsScenario>> SubmitAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return Fail<MsScenario>(g.Error!.Value, g.Message!);
        if (actor!.Role == RoleId.Cxmgr) return Fail<MsScenario>(Failure.Forbidden, "The CX manager publishes directly.");
        var s = await store.GetAsync(id, ct);
        if (s is null) return Fail<MsScenario>(Failure.NotFound, "No such scenario.");
        if (s.Status is not (MsStatus.Draft or MsStatus.SentBack)) return Fail<MsScenario>(Failure.Conflict, "Only a draft or a scenario sent back goes for approval.");
        var problems = Validate(s);
        if (problems.Count > 0) return ServiceResult<MsScenario>.Fail(Failure.Invalid, "The scenario is not ready.", problems);
        var next = s with { Status = MsStatus.Pending, SubmittedBy = actor.UserId, SubmittedAt = clock.UtcNow };
        await store.UpdateAsync(next, ct);
        await Log(actor, $"Sent Mystery shopper scenario '{Title(s)}' for approval", $"أرسل سيناريو المتسوق السري '{Title(s)}' للاعتماد", ct);
        return ServiceResult<MsScenario>.Ok(next);
    }

    public async Task<ServiceResult<MsScenario>> PublishAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return Fail<MsScenario>(g.Error!.Value, g.Message!);
        if (actor!.Role != RoleId.Cxmgr) return Fail<MsScenario>(Failure.Forbidden, "Only the CX manager publishes.");
        var s = await store.GetAsync(id, ct);
        if (s is null) return Fail<MsScenario>(Failure.NotFound, "No such scenario.");
        if (s.Status is MsStatus.Published or MsStatus.Retired) return Fail<MsScenario>(Failure.Conflict, "This scenario is already published.");
        var problems = Validate(s);
        if (problems.Count > 0) return ServiceResult<MsScenario>.Fail(Failure.Invalid, "The scenario is not ready to publish.", problems);
        var next = s with { Status = MsStatus.Published, DecidedBy = actor.UserId, DecidedAt = clock.UtcNow, Note = null };
        await store.UpdateAsync(next, ct);
        await Log(actor, $"Published Mystery shopper scenario '{Title(s)}'", $"نشر سيناريو المتسوق السري '{Title(s)}'", ct);
        return ServiceResult<MsScenario>.Ok(next);
    }

    public async Task<ServiceResult<MsScenario>> SendBackAsync(Actor? actor, string id, string? note, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return Fail<MsScenario>(g.Error!.Value, g.Message!);
        if (actor!.Role != RoleId.Cxmgr) return Fail<MsScenario>(Failure.Forbidden, "Only the CX manager sends a scenario back.");
        if (string.IsNullOrWhiteSpace(note)) return Fail<MsScenario>(Failure.Invalid, "Say what to change: a note is required.");
        var s = await store.GetAsync(id, ct);
        if (s is null) return Fail<MsScenario>(Failure.NotFound, "No such scenario.");
        if (s.Status != MsStatus.Pending) return Fail<MsScenario>(Failure.Conflict, "Only a scenario waiting for approval is sent back.");
        var next = s with { Status = MsStatus.SentBack, DecidedBy = actor.UserId, DecidedAt = clock.UtcNow, Note = note.Trim() };
        await store.UpdateAsync(next, ct);
        await Log(actor, $"Sent Mystery shopper scenario '{Title(s)}' back with a note", $"أعاد سيناريو المتسوق السري '{Title(s)}' مع ملاحظة", ct);
        return ServiceResult<MsScenario>.Ok(next);
    }

    public async Task<ServiceResult<MsScenario>> CopyFromAsync(Actor? actor, string sourceId, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return Fail<MsScenario>(g.Error!.Value, g.Message!);
        var s = await store.GetAsync(sourceId, ct);
        return s is null ? Fail<MsScenario>(Failure.NotFound, "No such scenario to copy.") : await CreateAsync(actor, new MsScenarioInput(s.TitleEn, s.TitleAr, s.TestsEn, s.TestsAr, s.Channel), ct);
    }

    /// <summary>Distribution can show the scenarios of the checklist's channel.</summary>
    public async Task<ServiceResult<IReadOnlyList<MsScenario>>> ListAsync(Actor? actor, MsStatus? status, MsChannel? channel, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return Fail<IReadOnlyList<MsScenario>>(g.Error!.Value, g.Message!);
        return ServiceResult<IReadOnlyList<MsScenario>>.Ok((await store.ListAsync(ct)).Where(s => (status is null || s.Status == status) && (channel is null || s.Channel == channel)).OrderBy(s => s.Id, StringComparer.Ordinal).ToList());
    }

    public async Task<ServiceResult<MsScenario>> GetAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        var g = await gate.CxSideAsync(actor, ct);
        if (!g.IsOk) return Fail<MsScenario>(g.Error!.Value, g.Message!);
        return await store.GetAsync(id, ct) is { } s ? ServiceResult<MsScenario>.Ok(s) : Fail<MsScenario>(Failure.NotFound, "No such scenario.");
    }
}

/// <summary>My inbox rows: the CX manager sees what waits for approval; the writer sees what was sent back (with the note) and what was published this week.</summary>
public sealed class MsInboxSource(IMsChecklistStore checklists, IMsScenarioStore scenarios) : IInboxSource
{
    private static readonly TimeSpan PublishedNotice = TimeSpan.FromDays(7);
    private const string Target = "/settings/mystery-shopper";

    public async Task<IReadOnlyList<InboxItem>> ItemsAsync(Actor actor, DateTimeOffset now, CancellationToken ct = default)
    {
        var items = new List<InboxItem>();
        var cks = await checklists.ListAsync(ct);
        var scs = await scenarios.ListAsync(ct);
        if (actor.Role == RoleId.Cxmgr)
        {
            foreach (var c in cks.Where(c => c.Status == MsStatus.Pending))
                items.Add(new InboxItem($"msck-approve:{c.Id}", InboxKind.Approve, new Bi($"Mystery shopper: approve checklist '{Clip(c)}'", $"المتسوق السري: اعتمد القائمة '{Clip(c)}'"), null, DayUnit.Wd, null, 1, $"{Target}?tab=checklists&id={c.Id}"));
            foreach (var s in scs.Where(s => s.Status == MsStatus.Pending))
                items.Add(new InboxItem($"mssc-approve:{s.Id}", InboxKind.Approve, new Bi($"Mystery shopper: approve scenario '{Clip(s)}'", $"المتسوق السري: اعتمد السيناريو '{Clip(s)}'"), null, DayUnit.Wd, null, 1, $"{Target}?tab=checklists&scenario={s.Id}"));
        }
        foreach (var c in cks.Where(c => c.CreatedBy == actor.UserId || c.SubmittedBy == actor.UserId))
        {
            if (c.Status == MsStatus.SentBack)
                items.Add(new InboxItem($"msck-back:{c.Id}", InboxKind.Do, new Bi($"Mystery shopper: '{Clip(c)}' was sent back: {c.Note}", $"المتسوق السري: أُعيدت '{Clip(c)}': {c.Note}"), null, DayUnit.Wd, null, 1, $"{Target}?tab=checklists&id={c.Id}"));
            else if (c.Status == MsStatus.Published && c.DecidedAt is { } at && now - at < PublishedNotice)
                items.Add(new InboxItem($"msck-pub:{c.Id}", InboxKind.Verify, new Bi($"Mystery shopper: '{Clip(c)}' is published", $"المتسوق السري: نُشرت '{Clip(c)}'"), null, DayUnit.Wd, null, 0, $"{Target}?tab=checklists&id={c.Id}"));
        }
        foreach (var s in scs.Where(s => s.CreatedBy == actor.UserId || s.SubmittedBy == actor.UserId))
        {
            if (s.Status == MsStatus.SentBack)
                items.Add(new InboxItem($"mssc-back:{s.Id}", InboxKind.Do, new Bi($"Mystery shopper: scenario '{Clip(s)}' was sent back: {s.Note}", $"المتسوق السري: أُعيد السيناريو '{Clip(s)}': {s.Note}"), null, DayUnit.Wd, null, 1, $"{Target}?tab=checklists&scenario={s.Id}"));
            else if (s.Status == MsStatus.Published && s.DecidedAt is { } at && now - at < PublishedNotice)
                items.Add(new InboxItem($"mssc-pub:{s.Id}", InboxKind.Verify, new Bi($"Mystery shopper: scenario '{Clip(s)}' is published", $"المتسوق السري: نُشر السيناريو '{Clip(s)}'"), null, DayUnit.Wd, null, 0, $"{Target}?tab=checklists&scenario={s.Id}"));
        }
        return items;
    }

    private static string Clip(MsChecklist c) { var t = c.NameEn.Length > 0 ? c.NameEn : c.NameAr; return t.Length > 60 ? t[..59] + "…" : t; }
    private static string Clip(MsScenario s) { var t = s.TitleEn.Length > 0 ? s.TitleEn : s.TitleAr; return t.Length > 60 ? t[..59] + "…" : t; }
}
