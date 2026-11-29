using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PsiCx.Domain;
using PsiCx.Rules;

namespace PsiCx.Application;

public interface IHrSurveyStore
{
    Task<IReadOnlyList<HrSurvey>> ListAsync(CancellationToken ct = default);
    Task<HrSurvey?> GetAsync(string id, CancellationToken ct = default);
    Task SaveAsync(HrSurvey s, CancellationToken ct = default);
    Task<IReadOnlyList<HrSurveyRecipient>> RecipientsAsync(string surveyId, CancellationToken ct = default);
    Task<IReadOnlyList<HrSurveyRecipient>> AllRecipientsAsync(CancellationToken ct = default);
    Task<HrSurveyRecipient?> RecipientByTokenHashAsync(string hash, CancellationToken ct = default);
    Task SaveRecipientsAsync(IReadOnlyList<HrSurveyRecipient> items, CancellationToken ct = default);
    /// <summary>False when this employee already answered (unique survey|key).</summary>
    Task<bool> TryAddResponseAsync(HrSurveyResponse r, CancellationToken ct = default);
    Task<IReadOnlyList<HrSurveyResponse>> ResponsesAsync(string surveyId, CancellationToken ct = default);
}

/// <summary>Sends one invitation or reminder on one channel. Odoo Links, email, WhatsApp, SMS are external (spec B3); until connected: not configured.</summary>
public interface IHrSurveySender
{
    Task<SendOutcome> SendAsync(HrSurvey survey, HrEmployee employee, HrSurveyChannel channel, string? link, bool reminder, CancellationToken ct = default);
}

public sealed class NoHrSurveySender : IHrSurveySender
{
    public Task<SendOutcome> SendAsync(HrSurvey survey, HrEmployee employee, HrSurveyChannel channel, string? link, bool reminder, CancellationToken ct = default) =>
        Task.FromResult(SendOutcome.NotConfigured);
}

/// <summary>Secret for the anonymous answer key and the base of the personal links. [Proposed]: config Integrations:HrSurveys:Secret, :LinkBase.</summary>
public sealed record HrSurveyOptions(string Secret, string LinkBase = "https://cx.psi.example/s/");

public sealed record HrSurveyInput(
    Bi Title, Bi Intro, bool Anonymous, int MinGroup, IReadOnlyList<HrSurveyQuestion>? Questions, HrAudience Audience,
    IReadOnlyList<HrSurveyChannel>? Channels, DateOnly OpensOn, DateOnly ClosesOn, IReadOnlyList<int>? RemindDaysBefore);

public sealed record HrLaunchResult(HrSurvey Survey, int Recipients, int OverCap, IReadOnlyList<string> Tokens);
public sealed record HrSurveyDefinition(string SurveyId, Bi Title, Bi Intro, bool Anonymous, IReadOnlyList<HrSurveyQuestion> Questions, DateOnly ClosesOn);
public sealed record HrGroupRate(string Group, int Recipients, int Answered, int? RatePct);
public sealed record HrQuestionResult(string QuestionId, Bi Text, HrSurveyQuestionType Type, int Answers, IReadOnlyDictionary<string, int> Options, double? Average, IReadOnlyList<HrTextAnswer> Texts);
public sealed record HrTextAnswer(string Text, string? EmployeeRef);
public sealed record HrSurveyResults(
    string SurveyId, int Recipients, int Answered, int? RatePct, bool Suppressed, IReadOnlyList<HrGroupRate> ByEnv, IReadOnlyList<HrGroupRate> ByDepartment,
    IReadOnlyList<HrGroupRate> ByJob, IReadOnlyList<HrGroupRate> ByCustomerFacing, IReadOnlyList<HrQuestionResult> Questions, IReadOnlyList<string> NotAnswered);

/// <summary>
/// Employee surveys (spec part B). The HR director builds, launches, closes and copies; the Super admin and the Admin view. Recipients
/// are frozen from the active employees at launch; each gets a personal single-use token (only its hash is stored). One answer per
/// employee, enforced by the response id (survey|employee, or survey|keyed hash when anonymous). Anonymous results never show a group
/// under minGroup and never carry employee refs.
/// </summary>
public sealed class HrSurveyService(IHrSurveyStore store, IHrStore hr, ISettingsStore settings, IHrSurveySender sender, IUserStore users, AuditService audit, IClock clock, HrSurveyOptions options)
{
    public const string Path = "/settings/hr-team";
    private static readonly TimeSpan Gulf = TimeSpan.FromHours(4);
    private static bool Builds(Actor a) => a.Role == RoleId.Hrmgr;
    private static bool Views(Actor a) => a.Role is RoleId.Hrmgr or RoleId.Admin or RoleId.Useradmin;
    private static ServiceResult<T> No<T>(Actor? a, string m) => a is null ? ServiceResult<T>.Fail(Failure.Unauthenticated, "Sign in first.") : ServiceResult<T>.Fail(Failure.Forbidden, m);
    private static DateOnly GulfDay(DateTimeOffset t) => DateOnly.FromDateTime((t + Gulf).UtcDateTime);
    private static int GulfHour(DateTimeOffset t) => (t + Gulf).Hour;

    public async Task<int> MaxPerMonthAsync(CancellationToken ct = default)
    {
        var v = await settings.CurrentAsync(SettingKeys.HrSurveySettings, ct);
        return v?.Value is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty("hrMaxPerMonth", out var m) && m.TryGetInt32(out var n) && n is >= 1 and <= 10 ? n : 2;
    }

    // ---- building -----------------------------------------------------------------------------------------------------

    public async Task<ServiceResult<IReadOnlyList<HrSurvey>>> ListAsync(Actor? actor, HrSurveyStatus? status, CancellationToken ct = default)
    {
        if (actor is null || !Views(actor)) return No<IReadOnlyList<HrSurvey>>(actor, "Employee surveys are the HR director's (the Super admin and the Admin view).");
        return ServiceResult<IReadOnlyList<HrSurvey>>.Ok((await store.ListAsync(ct)).Where(s => status is null || s.Status == status).OrderByDescending(s => s.CreatedAt).ToList());
    }

    public async Task<ServiceResult<HrSurvey>> GetAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        if (actor is null || !Views(actor)) return No<HrSurvey>(actor, "Employee surveys are the HR director's.");
        return await store.GetAsync(id, ct) is { } s ? ServiceResult<HrSurvey>.Ok(s) : ServiceResult<HrSurvey>.Fail(Failure.NotFound, "No such survey.");
    }

    private static HrSurvey Apply(HrSurvey s, HrSurveyInput i) => s with
    {
        Title = i.Title, Intro = i.Intro, Anonymous = i.Anonymous, MinGroup = i.MinGroup, Questions = i.Questions ?? [], Audience = i.Audience,
        Channels = (i.Channels ?? []).Distinct().ToList(), OpensOn = i.OpensOn, ClosesOn = i.ClosesOn, RemindDaysBefore = (i.RemindDaysBefore ?? []).Distinct().OrderByDescending(d => d).ToList(),
    };

    /// <summary>A draft is saved as it is (checked at launch). An id may be given (letters, digits, dashes) so the screen keeps its own.</summary>
    public async Task<ServiceResult<HrSurvey>> CreateAsync(Actor? actor, HrSurveyInput input, string? withId = null, CancellationToken ct = default)
    {
        if (actor is null || !Builds(actor)) return No<HrSurvey>(actor, "Only the HR director builds employee surveys.");
        if (withId is not null && !System.Text.RegularExpressions.Regex.IsMatch(withId, "^[A-Za-z0-9-]{3,80}$")) return ServiceResult<HrSurvey>.Fail(Failure.Invalid, "A survey id is letters, digits and dashes.");
        if (withId is not null && await store.GetAsync(withId, ct) is not null) return ServiceResult<HrSurvey>.Fail(Failure.Conflict, "A survey with this id exists.");
        var s = Apply(new HrSurvey(withId ?? $"hs-{Guid.NewGuid():N}"[..15], input.Title, input.Intro, HrSurveyStatus.Draft, false, 5, [], input.Audience, [], input.OpensOn, input.ClosesOn, [], actor.UserId, clock.UtcNow), input);
        await store.SaveAsync(s, ct);
        return ServiceResult<HrSurvey>.Ok(s);
    }

    /// <summary>Only a draft is edited; a launched survey is copied to a new draft instead.</summary>
    public async Task<ServiceResult<HrSurvey>> UpdateAsync(Actor? actor, string id, HrSurveyInput input, CancellationToken ct = default)
    {
        if (actor is null || !Builds(actor)) return No<HrSurvey>(actor, "Only the HR director edits employee surveys.");
        var s = await store.GetAsync(id, ct);
        if (s is null) return ServiceResult<HrSurvey>.Fail(Failure.NotFound, "No such survey.");
        if (s.Status != HrSurveyStatus.Draft) return ServiceResult<HrSurvey>.Fail(Failure.Conflict, "A launched survey is not edited: copy it to a new draft.");
        var next = Apply(s, input);
        await store.SaveAsync(next, ct);
        return ServiceResult<HrSurvey>.Ok(next);
    }

    public async Task<ServiceResult<HrSurvey>> CopyAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        if (actor is null || !Builds(actor)) return No<HrSurvey>(actor, "Only the HR director copies employee surveys.");
        var s = await store.GetAsync(id, ct);
        if (s is null) return ServiceResult<HrSurvey>.Fail(Failure.NotFound, "No such survey.");
        var copy = s with
        {
            Id = $"hs-{Guid.NewGuid():N}"[..15], Status = HrSurveyStatus.Draft, Title = new Bi($"{s.Title.En} (copy)", $"{s.Title.Ar} (نسخة)"),
            CreatedBy = actor.UserId, CreatedAt = clock.UtcNow, LaunchedAt = null, ClosedAt = null, Recipients = 0, CopiedFrom = s.Id,
        };
        await store.SaveAsync(copy, ct);
        await audit.RecordAsync(actor, AuditKind.HrSurveyCopied, new Bi($"Copied the employee survey “{s.Title.En}”", $"نسخ استبيان الموظفين «{s.Title.Ar}»"), Path, ct);
        return ServiceResult<HrSurvey>.Ok(copy);
    }

    private static List<MsQuestion> AsMs(IReadOnlyList<HrSurveyQuestion> qs) =>
        qs.Select((q, i) => new MsQuestion(q.Id, i + 1, q.Text.En, q.Text.Ar, (MsQuestionType)(int)q.Type,
            q.Options?.Select(o => new MsOption(o.Id, o.Label.En, o.Label.Ar, 0, false)).ToList(), 0, false, q.Required, q.ShowIf, null, null)).ToList();

    /// <summary>Spec B1: what stops a launch.</summary>
    public static IReadOnlyList<string> Validate(HrSurvey s, int audienceCount)
    {
        var p = new List<string>();
        if (string.IsNullOrWhiteSpace(s.Title.En) && string.IsNullOrWhiteSpace(s.Title.Ar)) p.Add("The survey needs a title.");
        if (s.Questions.Count == 0) p.Add("Add at least one question.");
        if (s.Questions.Select(q => q.Id).Distinct().Count() != s.Questions.Count) p.Add("Question ids must be unique.");
        if (s.Questions.Any(q => string.IsNullOrWhiteSpace(q.Text.En) && string.IsNullOrWhiteSpace(q.Text.Ar))) p.Add("Every question needs its text.");
        if (s.Questions.Any(q => q.Type is HrSurveyQuestionType.Single or HrSurveyQuestionType.Multi or HrSurveyQuestionType.Dropdown && (q.Options?.Count ?? 0) < 2))
            p.Add("A choice question needs at least two options.");
        for (var i = 0; i < s.Questions.Count; i++)
            if (s.Questions[i].ShowIf is { } c)
            {
                var at = s.Questions.ToList().FindIndex(x => x.Id == c.QuestionId);
                if (at < 0 || at >= i) { p.Add("A condition points to an earlier question."); break; }
            }
        if (s.Channels.Count == 0) p.Add("Choose at least one way to send it.");
        if (s.ClosesOn < s.OpensOn) p.Add("The survey closes on or after the day it opens.");
        if (audienceCount == 0) p.Add("Nobody matches the audience.");
        if (s.Anonymous && s.MinGroup < 3) p.Add("An anonymous survey shows groups of at least 3.");
        if (s.RemindDaysBefore.Any(d => d < 1 || d > 60)) p.Add("Reminders are 1 to 60 days before closing.");
        return p;
    }

    public static IReadOnlyList<HrEmployee> AudienceOf(HrAudience a, IReadOnlyList<HrEmployee> employees, DateOnly today) =>
        employees.Where(e => e.Active && (e.DepartedOn is null || e.DepartedOn > today)
            && (a.Envs.Count == 0 || a.Envs.Contains(e.EnvId))
            && (a.Departments.Count == 0 || a.Departments.Contains(e.DepartmentId.ToString()))
            && (a.Jobs.Count == 0 || a.Jobs.Contains(e.JobId.ToString()))
            && (a.CustomerFacing == HrCustomerFacing.All || e.CustomerFacing == (a.CustomerFacing == HrCustomerFacing.Yes))
            && (a.MinTenureDays == 0 || today.DayNumber - e.JoinedOn.DayNumber >= a.MinTenureDays)).ToList();

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    /// <summary>
    /// Launches a draft: validates (B1), freezes the recipients from the active employees, makes one personal token each. Employees over the
    /// monthly cap (hrMaxPerMonth invitations in 30 days, reminders not counted) are reported; the launch needs <paramref name="confirmOverCap"/> then (B4).
    /// The tokens are returned once (for the senders and the QR page) and never stored.
    /// </summary>
    public async Task<ServiceResult<HrLaunchResult>> LaunchAsync(Actor? actor, string id, bool confirmOverCap, CancellationToken ct = default)
    {
        if (actor is null || !Builds(actor)) return No<HrLaunchResult>(actor, "Only the HR director launches employee surveys.");
        var s = await store.GetAsync(id, ct);
        if (s is null) return ServiceResult<HrLaunchResult>.Fail(Failure.NotFound, "No such survey.");
        if (s.Status != HrSurveyStatus.Draft) return ServiceResult<HrLaunchResult>.Fail(Failure.Conflict, "This survey was already launched.");
        var now = clock.UtcNow;
        var today = GulfDay(now);
        if (s.ClosesOn < today) return ServiceResult<HrLaunchResult>.Fail(Failure.Invalid, "The closing day has passed.");
        var people = AudienceOf(s.Audience, await hr.EmployeesAsync(ct), today);
        var problems = Validate(s, people.Count);
        if (problems.Count > 0) return ServiceResult<HrLaunchResult>.Fail(Failure.Invalid, "The survey is not ready to launch.", problems);

        var max = await MaxPerMonthAsync(ct);
        var recent = (await store.AllRecipientsAsync(ct)).Where(r => r.SentAt is { } at && now - at < TimeSpan.FromDays(30)).GroupBy(r => r.EmployeeRef).ToDictionary(g => g.Key, g => g.Count());
        var over = people.Count(e => recent.GetValueOrDefault(e.Ref) >= max);
        if (over > 0 && !confirmOverCap)
            return ServiceResult<HrLaunchResult>.Fail(Failure.Conflict, $"{over} employees already had {max} survey invitations in the last 30 days. Confirm to launch anyway, or narrow the audience.");

        var tokens = new List<string>();
        var recipients = people.Select(e =>
        {
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            tokens.Add(token);
            return new HrSurveyRecipient($"{s.Id}|{e.Ref}", s.Id, e.Ref, Hash(token), null, [], null);
        }).ToList();
        await store.SaveRecipientsAsync(recipients, ct);
        var launched = s with { Status = s.OpensOn <= today ? HrSurveyStatus.Live : HrSurveyStatus.Scheduled, LaunchedAt = now, Recipients = recipients.Count };
        await store.SaveAsync(launched, ct);
        await audit.RecordAsync(actor, AuditKind.HrSurveyLaunched,
            new Bi($"Launched the employee survey “{s.Title.En}” to {recipients.Count} employees by {string.Join(", ", s.Channels)}",
                   $"أطلق استبيان الموظفين «{s.Title.Ar}» إلى {recipients.Count} موظفاً عبر {string.Join("، ", s.Channels)}"), Path, ct);
        return ServiceResult<HrLaunchResult>.Ok(new HrLaunchResult(launched, recipients.Count, over, tokens));
    }

    public async Task<ServiceResult<HrSurvey>> CloseAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        if (actor is null || !Builds(actor)) return No<HrSurvey>(actor, "Only the HR director closes employee surveys.");
        var s = await store.GetAsync(id, ct);
        if (s is null) return ServiceResult<HrSurvey>.Fail(Failure.NotFound, "No such survey.");
        if (s.Status is not (HrSurveyStatus.Live or HrSurveyStatus.Scheduled)) return ServiceResult<HrSurvey>.Fail(Failure.Conflict, "Only a launched survey is closed.");
        var closed = s with { Status = HrSurveyStatus.Closed, ClosedAt = clock.UtcNow };
        await store.SaveAsync(closed, ct);
        await audit.RecordAsync(actor, AuditKind.HrSurveyClosed, new Bi($"Closed the employee survey “{s.Title.En}”", $"أغلق استبيان الموظفين «{s.Title.Ar}»"), Path, ct);
        return ServiceResult<HrSurvey>.Ok(closed);
    }

    // ---- sending, reminders, closing (B4): run every few minutes --------------------------------------------------------

    /// <summary>Opens scheduled surveys, sends the invitations from 09:00 Gulf time on the opening day, the reminders at 09:00 on each reminder day
    /// (only to who has not answered), drops departed employees, and closes a survey after 23:59 of its closing day. Returns the sends made.</summary>
    public async Task<int> RunDueAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var today = GulfDay(now);
        var sends = 0;
        var employees = (await hr.EmployeesAsync(ct)).ToDictionary(e => e.Ref);
        foreach (var s in await store.ListAsync(ct))
        {
            if (s.Status is not (HrSurveyStatus.Scheduled or HrSurveyStatus.Live)) continue;
            var cur = s;
            if (today > s.ClosesOn) { await store.SaveAsync(s with { Status = HrSurveyStatus.Closed, ClosedAt = now }, ct); continue; }
            if (s.Status == HrSurveyStatus.Scheduled && today >= s.OpensOn) await store.SaveAsync(cur = s with { Status = HrSurveyStatus.Live }, ct);
            if (cur.Status != HrSurveyStatus.Live || GulfHour(now) < 9) continue;
            var changed = new List<HrSurveyRecipient>();
            var reminderDay = cur.RemindDaysBefore.Any(d => cur.ClosesOn.AddDays(-d) == today);
            foreach (var r in await store.RecipientsAsync(cur.Id, ct))
            {
                if (r.Removed || r.AnsweredAt is not null) continue;
                if (!employees.TryGetValue(r.EmployeeRef, out var e) || !e.Active || e.DepartedOn is { } d && d <= today) { changed.Add(r with { Removed = true }); continue; }
                var first = r.SentAt is null;
                var remind = !first && reminderDay && !r.RemindedAt.Any(x => GulfDay(x) == today);
                if (!first && !remind) continue;
                var any = false;
                foreach (var ch in cur.Channels)
                    if (await sender.SendAsync(cur, e, ch, ch == HrSurveyChannel.Qr ? null : options.LinkBase, reminder: !first, ct) == SendOutcome.Sent) any = true;
                if (!any) continue; // nothing connected: stays unsent, never marked sent
                sends++;
                changed.Add(first ? r with { SentAt = now } : r with { RemindedAt = [.. r.RemindedAt, now] });
            }
            if (changed.Count > 0) await store.SaveRecipientsAsync(changed, ct);
        }
        return sends;
    }

    // ---- answering (B2): the employee's side -----------------------------------------------------------------------------

    private async Task<(HrSurvey? S, HrSurveyRecipient? R, ServiceResult<T>? Fail)> Open<T>(string token, CancellationToken ct)
    {
        var r = string.IsNullOrWhiteSpace(token) ? null : await store.RecipientByTokenHashAsync(Hash(token), ct);
        if (r is null || r.Removed) return (null, null, ServiceResult<T>.Fail(Failure.Forbidden, "This link is not valid for you."));
        var s = await store.GetAsync(r.SurveyId, ct);
        if (s is null) return (null, null, ServiceResult<T>.Fail(Failure.Forbidden, "This link is not valid for you."));
        if (s.Status == HrSurveyStatus.Closed || GulfDay(clock.UtcNow) > s.ClosesOn) return (s, r, ServiceResult<T>.Fail(Failure.Gone, "This survey is closed."));
        if (s.Status != HrSurveyStatus.Live && GulfDay(clock.UtcNow) < s.OpensOn) return (s, r, ServiceResult<T>.Fail(Failure.Conflict, "This survey is not open yet."));
        return (s, r, null);
    }

    public async Task<ServiceResult<HrSurveyDefinition>> DefinitionAsync(string token, CancellationToken ct = default)
    {
        var (s, r, fail) = await Open<HrSurveyDefinition>(token, ct);
        if (fail is not null) return fail;
        if (r!.AnsweredAt is not null) return ServiceResult<HrSurveyDefinition>.Fail(Failure.Conflict, "You have already answered this survey.");
        return ServiceResult<HrSurveyDefinition>.Ok(new HrSurveyDefinition(s!.Id, s.Title, s.Intro, s.Anonymous, s.Questions, s.ClosesOn));
    }

    /// <summary>A submit is final. 409 when this employee already answered (on any channel), 410 when closed, 403 when not a recipient.</summary>
    public async Task<ServiceResult<bool>> RespondAsync(string token, IReadOnlyDictionary<string, JsonElement> answers, HrSurveyChannel channel, CancellationToken ct = default)
    {
        var (s, r, fail) = await Open<bool>(token, ct);
        if (fail is not null) return fail;
        if (r!.AnsweredAt is not null) return ServiceResult<bool>.Fail(Failure.Conflict, "You have already answered this survey.");
        var ms = AsMs(s!.Questions);
        var missing = MsDynamic.Missing(ms, answers);
        if (missing.Count > 0) return ServiceResult<bool>.Fail(Failure.Invalid, "Some required questions have no answer.", missing);
        var kept = MsDynamic.Visible(ms, answers).Where(q => answers.ContainsKey(q.Id!)).ToDictionary(q => q.Id!, q => answers[q.Id!].Clone());
        var e = (await hr.EmployeesAsync(ct)).FirstOrDefault(x => x.Ref == r.EmployeeRef);
        var key = s.Anonymous ? Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(options.Secret), Encoding.UTF8.GetBytes($"{s.Id}|{r.EmployeeRef}"))).ToLowerInvariant() : r.EmployeeRef;
        var response = new HrSurveyResponse($"{s.Id}|{key}", s.Id, s.Anonymous ? null : r.EmployeeRef, clock.UtcNow, channel, kept,
            e?.EnvId ?? EnvId.Dub, e?.DepartmentId.ToString() ?? "", e?.JobId.ToString() ?? "", e?.CustomerFacing ?? false);
        if (!await store.TryAddResponseAsync(response, ct)) return ServiceResult<bool>.Fail(Failure.Conflict, "You have already answered this survey.");
        await store.SaveRecipientsAsync([r with { AnsweredAt = clock.UtcNow }], ct);
        return ServiceResult<bool>.Ok(true);
    }

    // ---- results and export (B5) ---------------------------------------------------------------------------------------

    public async Task<ServiceResult<HrSurveyResults>> ResultsAsync(Actor? actor, string id, EnvId? env, string? department, CancellationToken ct = default)
    {
        if (actor is null || !Views(actor)) return No<HrSurveyResults>(actor, "Employee survey results are the HR director's (the Super admin and the Admin view).");
        var s = await store.GetAsync(id, ct);
        if (s is null) return ServiceResult<HrSurveyResults>.Fail(Failure.NotFound, "No such survey.");
        var employees = (await hr.EmployeesAsync(ct)).ToDictionary(e => e.Ref);
        var recipients = (await store.RecipientsAsync(id, ct)).Where(r => !r.Removed && employees.ContainsKey(r.EmployeeRef)).ToList();
        var responses = (await store.ResponsesAsync(id, ct)).ToList();
        bool InSlice(EnvId e, string dep) => (env is null || e == env) && (department is null || dep == department);
        recipients = recipients.Where(r => InSlice(employees[r.EmployeeRef].EnvId, employees[r.EmployeeRef].DepartmentId.ToString())).ToList();
        responses = responses.Where(r => InSlice(r.EnvId, r.Department)).ToList();
        var min = s.Anonymous ? Math.Max(3, s.MinGroup) : 0;
        int? Rate(int n, int a) => n == 0 ? null : (int)Math.Round(100.0 * a / n);
        // anonymous: a group under minGroup answers shows no numbers at all (not even its count of answers)
        List<HrGroupRate> By(Func<HrEmployee, string> recKey, Func<HrSurveyResponse, string> resKey) =>
            recipients.GroupBy(r => recKey(employees[r.EmployeeRef])).Select(g =>
            {
                var answered = responses.Count(x => resKey(x) == g.Key);
                return s.Anonymous && answered < min ? new HrGroupRate(g.Key, g.Count(), 0, null) : new HrGroupRate(g.Key, g.Count(), answered, Rate(g.Count(), answered));
            }).OrderBy(g => g.Group).ToList();
        var suppressed = s.Anonymous && responses.Count < min;
        var questions = suppressed ? [] : s.Questions.Select(q =>
        {
            var vals = responses.Where(r => r.Answers.ContainsKey(q.Id)).Select(r => (r, v: r.Answers[q.Id])).ToList();
            var opts = new Dictionary<string, int>();
            double? avg = null;
            var texts = new List<HrTextAnswer>();
            foreach (var (r, v) in vals)
            {
                if (v.ValueKind == JsonValueKind.Array) foreach (var x in v.EnumerateArray()) { if (x.ValueKind == JsonValueKind.String) opts[x.GetString()!] = opts.GetValueOrDefault(x.GetString()!) + 1; }
                else if (q.Type == HrSurveyQuestionType.Text && v.ValueKind == JsonValueKind.String) texts.Add(new HrTextAnswer(v.GetString()!, s.Anonymous ? null : r.EmployeeRef));
                else if (v.ValueKind == JsonValueKind.String) opts[v.GetString()!] = opts.GetValueOrDefault(v.GetString()!) + 1;
            }
            if (q.Type == HrSurveyQuestionType.Rating)
            {
                var nums = vals.Where(x => x.v.ValueKind == JsonValueKind.Number).Select(x => x.v.GetDouble()).ToList();
                avg = nums.Count == 0 ? null : Math.Round(nums.Average(), 2);
                foreach (var n in nums) opts[n.ToString("0")] = opts.GetValueOrDefault(n.ToString("0")) + 1;
            }
            return new HrQuestionResult(q.Id, q.Text, q.Type, vals.Count, opts, avg, texts);
        }).ToList();
        var notAnswered = s.Anonymous ? [] : recipients.Where(r => r.AnsweredAt is null).Select(r => r.EmployeeRef).OrderBy(x => x).ToList();
        return ServiceResult<HrSurveyResults>.Ok(new HrSurveyResults(id, recipients.Count, suppressed ? 0 : responses.Count, suppressed ? null : Rate(recipients.Count, responses.Count), suppressed,
            By(e => e.EnvId.ToString().ToLowerInvariant(), r => r.EnvId.ToString().ToLowerInvariant()), By(e => e.DepartmentId.ToString(), r => r.Department),
            By(e => e.JobId.ToString(), r => r.Job), By(e => e.CustomerFacing ? "yes" : "no", r => r.CustomerFacing ? "yes" : "no"), questions, notAnswered));
    }

    /// <summary>CSV of the answers through the per-person export permission; audited. Anonymous exports never carry employee refs; under minGroup there is nothing to export.</summary>
    public async Task<ServiceResult<string>> ExportAsync(Actor? actor, string id, CancellationToken ct = default)
    {
        if (actor is null || !Views(actor)) return No<string>(actor, "Employee survey results are the HR director's.");
        if ((await users.GetAsync(actor.UserId, ct))?.CanExport != true) return ServiceResult<string>.Fail(Failure.Forbidden, "Exporting needs the export permission (given per person by the Super admin).");
        var s = await store.GetAsync(id, ct);
        if (s is null) return ServiceResult<string>.Fail(Failure.NotFound, "No such survey.");
        var responses = await store.ResponsesAsync(id, ct);
        if (s.Anonymous && responses.Count < Math.Max(3, s.MinGroup)) return ServiceResult<string>.Fail(Failure.Conflict, "Too few answers to export an anonymous survey.");
        static string Cell(string? v) => v is null ? "" : v.Contains(',') || v.Contains('"') || v.Contains('\n') ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
        var sb = new StringBuilder();
        var head = new List<string> { "submitted_at", "channel", "environment", "department", "job", "customer_facing" };
        if (!s.Anonymous) head.Insert(0, "employee");
        head.AddRange(s.Questions.Select(q => q.Id));
        sb.AppendLine(string.Join(',', head));
        foreach (var r in responses.OrderBy(r => r.SubmittedAt))
        {
            var row = new List<string?> { r.SubmittedAt.ToString("u"), r.Channel.ToString(), r.EnvId.ToString(), r.Department, r.Job, r.CustomerFacing ? "yes" : "no" };
            if (!s.Anonymous) row.Insert(0, r.EmployeeRef);
            row.AddRange(s.Questions.Select(q => r.Answers.TryGetValue(q.Id, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()) : null));
            sb.AppendLine(string.Join(',', row.Select(Cell)));
        }
        await audit.RecordAsync(actor, AuditKind.DataExported, new Bi($"Exported the answers of the employee survey “{s.Title.En}” ({responses.Count})", $"صدّر إجابات استبيان الموظفين «{s.Title.Ar}» ({responses.Count})"), Path, ct);
        return ServiceResult<string>.Ok(sb.ToString());
    }
}
