using System.Text.Json;
using PsiCx.Domain;
using PsiCx.Rules;
using PsiCx.Rules.Access;

namespace PsiCx.Application;

/// <summary>The CX manager's links: BrightCall campaign name to its type and the portal campaign it belongs to.</summary>
public interface ICampaignLinkSource
{
    Task<IReadOnlyDictionary<string, CampaignLink>> OverridesAsync(CancellationToken ct = default);
}

public sealed class SettingsCampaignLinkSource(ISettingsStore settings) : ICampaignLinkSource
{
    public async Task<IReadOnlyDictionary<string, CampaignLink>> OverridesAsync(CancellationToken ct = default)
    {
        if ((await settings.CurrentAsync(SettingKeys.CampaignLinks, ct))?.Value is not { ValueKind: JsonValueKind.Object } v) return new Dictionary<string, CampaignLink>();
        try { return v.Deserialize<Dictionary<string, CampaignLink>>(PsiJson.Create()) ?? []; }
        catch (JsonException) { return new Dictionary<string, CampaignLink>(); }
    }
}

/// <summary>The links setting: campaign name to { kind, linkedTo }. A marketing link is a Marketing code (MKT-YYYY-NNN); a CX interview link is the Close the loop campaign id; HR and test link to nothing.</summary>
public sealed class CampaignLinksValidator : ISettingValidator
{
    public bool Handles(string key) => key == SettingKeys.CampaignLinks;

    public string? Validate(JsonElement value, JsonElement? previous)
    {
        if (value.ValueKind != JsonValueKind.Object) return "The campaign links are an object: campaign name to its type and link.";
        foreach (var p in value.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(p.Name)) return "A campaign name cannot be empty.";
            CampaignLink? link;
            try { link = p.Value.Deserialize<CampaignLink>(PsiJson.Create()); }
            catch (JsonException) { return $"'{p.Name}' needs a type (marketing, cx_interview, hr or test) and a link or null."; }
            if (link is null) return $"'{p.Name}' needs a type and a link.";
            if (link.Kind is CampaignKind.Hr or CampaignKind.Test && link.LinkedTo is not null) return $"'{p.Name}' is {link.Kind.ToString().ToLowerInvariant()}: it links to nothing.";
            if (link.Kind == CampaignKind.Marketing && link.LinkedTo is { } code && !CampaignLinks.IsMarketingCode(code)) return $"'{p.Name}': a Marketing campaign code looks like MKT-2026-031.";
            if (link.Kind == CampaignKind.CxInterview && link.LinkedTo is { } id && string.IsNullOrWhiteSpace(id)) return $"'{p.Name}': the Close the loop campaign id is empty.";
        }
        return null;
    }
}

public interface IContactTouchStore
{
    /// <summary>Adds the touches whose key is new; returns how many were added.</summary>
    Task<int> AddRangeAsync(IReadOnlyList<ContactTouch> touches, CancellationToken ct = default);
    Task<IReadOnlyList<ContactTouch>> ListAsync(CancellationToken ct = default);
}

public sealed record ContactProfile(string? Name, string? Persona);

/// <summary>Customer name and persona by CRM id. The real one reads the CRM and the personas; until then the id is all there is.</summary>
public interface IContactProfiles
{
    Task<IReadOnlyDictionary<string, ContactProfile>> GetAsync(IEnumerable<string> crmContactIds, CancellationToken ct = default);
}

public sealed class NoContactProfiles : IContactProfiles
{
    public Task<IReadOnlyDictionary<string, ContactProfile>> GetAsync(IEnumerable<string> crmContactIds, CancellationToken ct = default) => Task.FromResult<IReadOnlyDictionary<string, ContactProfile>>(new Dictionary<string, ContactProfile>());
}

/// <summary>One attempt as the BrightCall call log or the marketing platform's send log reports it.</summary>
public sealed record TouchIn(string? CrmContactId, EnvId EnvId, DateTimeOffset At, string Campaign, TouchChannel Channel, string Status, int? DurationSec = null, string? ExternalId = null);
public sealed record TouchSyncResult(int Received, int Added, int Duplicates);

public sealed record RepeatLine(
    string CrmContactId, string? Name, string? Persona, EnvId EnvId, int Total, int Calls, ChannelCounts ByChannel, IReadOnlyList<CampaignCount> PerCampaign, int MaxInOne, DateTimeOffset Last);
public sealed record RepeatPage(int Total, int Page, int Size, IReadOnlyList<RepeatLine> Rows);
public sealed record TouchLine(DateTimeOffset At, EnvId EnvId, string Campaign, TouchChannel Channel, string Status, int? DurationSec);
public sealed record RepeatDetail(string CrmContactId, string? Name, string? Persona, int Total, IReadOnlyList<TouchLine> Attempts);

/// <summary>The period of an Overview or Repeat contacts request: the last N days, or a from-to range (both days included, Gulf time).</summary>
public static class AiCallPeriod
{
    public const int MaxBackDays = 730;

    public static ServiceResult<(DateOnly From, DateOnly To)> Resolve(DateTimeOffset now, int? days, DateOnly? from, DateOnly? to)
    {
        var today = DateOnly.FromDateTime(UaeTime.ToWall(now));
        if (from is null && to is null)
        {
            var d = days ?? 30;
            return d is < 1 or > 365 ? ServiceResult<(DateOnly, DateOnly)>.Fail(Failure.Invalid, "The period is 1 to 365 days.") : ServiceResult<(DateOnly, DateOnly)>.Ok((today.AddDays(-(d - 1)), today));
        }
        if (from is null) return ServiceResult<(DateOnly, DateOnly)>.Fail(Failure.Invalid, "A range needs a from date.");
        var end = to ?? today;
        if (from > end) return ServiceResult<(DateOnly, DateOnly)>.Fail(Failure.Invalid, "The range starts after it ends.");
        if (from < today.AddDays(-MaxBackDays)) return ServiceResult<(DateOnly, DateOnly)>.Fail(Failure.Invalid, "Daily totals are kept for two years.");
        return ServiceResult<(DateOnly, DateOnly)>.Ok((from.Value, end));
    }

    /// <summary>The campaigns of the chosen types; null means the customer campaigns (marketing and CX interviews).</summary>
    public static Func<string, bool> Counted(IReadOnlyList<CampaignKind>? kinds, IReadOnlyDictionary<string, CampaignLink> links)
    {
        var set = (kinds is { Count: > 0 } ? kinds : CampaignLinks.CustomerKinds).ToHashSet();
        return name => set.Contains(CampaignLinks.Of(name, links).Link.Kind);
    }
}

/// <summary>
/// The contact attempt index (26 Nov): one compact line per attempt, so CX can see who was contacted again and again, in one campaign and across campaigns.
/// There is no contact limit: the portal only shows it. CX manager and CX team. Names follow the customer-name rule; a role without names sees the CRM id.
/// </summary>
public sealed class ContactRepeatService(IContactTouchStore store, IContactProfiles profiles, ICampaignLinkSource links, IClock clock)
{
    public const int MaxBatch = 5000;

    private static bool IsCx(Actor a) => a.Role is RoleId.Cxmgr or RoleId.Cxteam;
    private static ServiceResult<T> Deny<T>(Actor? a) => a is null ? ServiceResult<T>.Fail(Failure.Unauthenticated, "Sign in first.") : ServiceResult<T>.Fail(Failure.Forbidden, "Repeat contacts are for the CX manager and the CX team.");
    private static ServiceResult<T> Invalid<T>(string m) => ServiceResult<T>.Fail(Failure.Invalid, m);
    private static readonly HashSet<string> MessageStatuses = ["delivered", "read", "replied", "failed"];

    /// <summary>The BrightCall call log and the marketing platform's send log feed the index. A line without a CRM contact is counted but not listed by person. CX roles post it until the integrations have their own credential. [Proposed]</summary>
    public async Task<ServiceResult<TouchSyncResult>> IngestAsync(Actor? actor, IReadOnlyList<TouchIn> batch, CancellationToken ct = default)
    {
        if (actor is null || !IsCx(actor)) return Deny<TouchSyncResult>(actor);
        if (batch.Count > MaxBatch) return Invalid<TouchSyncResult>($"A batch holds at most {MaxBatch} attempts.");
        var now = clock.UtcNow.AddMinutes(5);
        var list = new List<ContactTouch>();
        foreach (var t in batch)
        {
            if (string.IsNullOrWhiteSpace(t.Campaign) || string.IsNullOrWhiteSpace(t.Status)) return Invalid<TouchSyncResult>("An attempt needs a campaign and a status.");
            if (t.At > now) return Invalid<TouchSyncResult>("An attempt cannot be in the future.");
            if (t.DurationSec is < 0) return Invalid<TouchSyncResult>("Talk time cannot be negative.");
            if (t.Channel != TouchChannel.AiCall && t.DurationSec is not null) return Invalid<TouchSyncResult>("Only a call has a duration.");
            if (t.Channel != TouchChannel.AiCall && !MessageStatuses.Contains(t.Status)) return Invalid<TouchSyncResult>("A message status is delivered, read, replied or failed.");
            var crm = string.IsNullOrWhiteSpace(t.CrmContactId) ? null : t.CrmContactId.Trim();
            // the call id or message id is the key; without one, the same contact, time, campaign and channel is the same attempt
            var key = !string.IsNullOrWhiteSpace(t.ExternalId) ? $"{t.Channel}:{t.ExternalId.Trim()}" : $"{crm}|{t.At.UtcTicks}|{t.Campaign.Trim()}|{t.Channel}";
            list.Add(new ContactTouch(crm, t.EnvId, t.At, t.Campaign.Trim(), t.Channel, t.Status.Trim(), t.DurationSec, key));
        }
        var added = await store.AddRangeAsync(list, ct);
        return ServiceResult<TouchSyncResult>.Ok(new TouchSyncResult(list.Count, added, list.Count - added));
    }

    private async Task<ServiceResult<(RepeatFilter F, IReadOnlyList<ContactTouch> All)>> PrepareAsync(Actor actor, int? days, DateOnly? from, DateOnly? to, EnvId? env, IReadOnlyList<CampaignKind>? kinds, string? campaign, CancellationToken ct)
    {
        var period = AiCallPeriod.Resolve(clock.UtcNow, days, from, to);
        if (!period.IsOk) return ServiceResult<(RepeatFilter, IReadOnlyList<ContactTouch>)>.Fail(period.Error!.Value, period.Message!);
        var scope = EnvAccess.Effective(actor, env);
        if (!scope.IsOk) return ServiceResult<(RepeatFilter, IReadOnlyList<ContactTouch>)>.Fail(scope.Error!.Value, scope.Message!);
        var f = new RepeatFilter(period.Value.From, period.Value.To, scope.Value, string.IsNullOrWhiteSpace(campaign) ? null : campaign, AiCallPeriod.Counted(kinds, await links.OverridesAsync(ct)));
        return ServiceResult<(RepeatFilter, IReadOnlyList<ContactTouch>)>.Ok((f, await store.ListAsync(ct)));
    }

    public async Task<ServiceResult<RepeatSummary>> SummaryAsync(Actor? actor, int? days, DateOnly? from, DateOnly? to, EnvId? env, IReadOnlyList<CampaignKind>? kinds, string? campaign, CancellationToken ct = default)
    {
        if (actor is null || !IsCx(actor)) return Deny<RepeatSummary>(actor);
        var p = await PrepareAsync(actor, days, from, to, env, kinds, campaign, ct);
        if (!p.IsOk) return ServiceResult<RepeatSummary>.Fail(p.Error!.Value, p.Message!);
        var (f, all) = p.Value;
        var unlisted = ContactRepeats.Inside(all, f).Count(t => t.CrmContactId is null);
        return ServiceResult<RepeatSummary>.Ok(ContactRepeats.Summarize(ContactRepeats.Rows(all, f), unlisted));
    }

    /// <summary>Customers ordered by attempts, with at least <paramref name="min"/> attempts (default 2). Names only for roles that may see them.</summary>
    public async Task<ServiceResult<RepeatPage>> ListAsync(Actor? actor, int? days, DateOnly? from, DateOnly? to, EnvId? env, IReadOnlyList<CampaignKind>? kinds, string? campaign, int min, int page, int size, CancellationToken ct = default)
    {
        if (actor is null || !IsCx(actor)) return Deny<RepeatPage>(actor);
        if (min < 1) return Invalid<RepeatPage>("The minimum is at least one attempt.");
        if (page < 1 || size is < 1 or > 100) return Invalid<RepeatPage>("Page from 1, size 1 to 100.");
        var p = await PrepareAsync(actor, days, from, to, env, kinds, campaign, ct);
        if (!p.IsOk) return ServiceResult<RepeatPage>.Fail(p.Error!.Value, p.Message!);
        var rows = ContactRepeats.Rows(p.Value.All, p.Value.F).Where(r => r.Total >= min).ToList();
        var slice = rows.Skip((page - 1) * size).Take(size).ToList();
        var who = await profiles.GetAsync(slice.Select(r => r.CrmContactId), ct);
        var names = Permissions.CanViewCustomerNames(actor.Role);
        var lines = slice.Select(r =>
        {
            who.TryGetValue(r.CrmContactId, out var pr);
            return new RepeatLine(r.CrmContactId, names ? pr?.Name : null, pr?.Persona, r.EnvId, r.Total, r.Calls, r.ByChannel, r.PerCampaign, r.MaxInOne, r.Last);
        }).ToList();
        return ServiceResult<RepeatPage>.Ok(new RepeatPage(rows.Count, page, size, lines));
    }

    /// <summary>Every attempt of one customer, newest first. Loaded only when the person is opened.</summary>
    public async Task<ServiceResult<RepeatDetail>> DetailAsync(Actor? actor, string crmContactId, int? days, DateOnly? from, DateOnly? to, IReadOnlyList<CampaignKind>? kinds, CancellationToken ct = default)
    {
        if (actor is null || !IsCx(actor)) return Deny<RepeatDetail>(actor);
        var p = await PrepareAsync(actor, days, from, to, null, kinds, null, ct);
        if (!p.IsOk) return ServiceResult<RepeatDetail>.Fail(p.Error!.Value, p.Message!);
        var mine = ContactRepeats.Inside(p.Value.All.Where(t => t.CrmContactId == crmContactId), p.Value.F).OrderByDescending(t => t.At).ToList();
        if (mine.Count == 0) return ServiceResult<RepeatDetail>.Fail(Failure.NotFound, "No attempts for this customer in this period.");
        var who = await profiles.GetAsync([crmContactId], ct);
        who.TryGetValue(crmContactId, out var pr);
        return ServiceResult<RepeatDetail>.Ok(new RepeatDetail(crmContactId, Permissions.CanViewCustomerNames(actor.Role) ? pr?.Name : null, pr?.Persona, mine.Count,
            mine.Select(t => new TouchLine(t.At, t.EnvId, t.Campaign, t.Channel, t.Status, t.DurationSec)).ToList()));
    }
}

public sealed record CampaignLinkLine(string Campaign, CampaignKind Kind, string? LinkedTo, bool Edited, bool Auto, bool NeedsLink);
public sealed record CampaignLinkList(IReadOnlyList<CampaignLinkLine> Campaigns, int Unlinked);

/// <summary>The numbers a Marketing campaign (or a Close the loop campaign) shows for its AI calling block.</summary>
public sealed record LinkedCampaignNumbers(
    string LinkedTo, IReadOnlyList<string> Campaigns, int Calls, double? AnswerRatePct, int DropsAtGreeting, int Leads, decimal AiCost,
    int CustomersCalledTwiceOrMore, decimal? CostPerLeadWithAi);

/// <summary>Which BrightCall campaign belongs to which portal campaign, and the AI calling numbers read through that link.</summary>
public sealed class CampaignLinkService(IAiCallStore store, IContactTouchStore touches, ICampaignLinkSource links, AiCallService calls, IClock clock)
{
    private static bool CanSee(Actor a) => a.Role is RoleId.Cxmgr or RoleId.Cxteam || PageAccess.CanAccessPath(a.Role, "/settings/campaign-audit");
    private static ServiceResult<T> Deny<T>(Actor? a) => a is null ? ServiceResult<T>.Fail(Failure.Unauthenticated, "Sign in first.") : ServiceResult<T>.Fail(Failure.Forbidden, "Campaign links are not open to your role.");

    private async Task<IReadOnlyList<string>> KnownAsync(CancellationToken ct) =>
        (await store.RowsAsync(ct)).Select(r => r.Campaign).Concat((await store.CampaignsAsync(ct)).Select(c => c.Campaign))
            .Concat((await touches.ListAsync(ct)).Select(t => t.Campaign)).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();

    /// <summary>Every campaign that has arrived, with its type and link. A customer campaign (marketing or CX interview) with no link is the warning.</summary>
    public async Task<ServiceResult<CampaignLinkList>> LinksAsync(Actor? actor, CancellationToken ct = default)
    {
        if (actor is null || actor.Role is not (RoleId.Cxmgr or RoleId.Cxteam)) return Deny<CampaignLinkList>(actor);
        var o = await links.OverridesAsync(ct);
        var list = (await KnownAsync(ct)).Select(c =>
        {
            var (l, edited, auto) = CampaignLinks.Of(c, o);
            return new CampaignLinkLine(c, l.Kind, l.LinkedTo, edited, auto, CampaignLinks.CustomerKinds.Contains(l.Kind) && l.LinkedTo is null);
        }).ToList();
        return ServiceResult<CampaignLinkList>.Ok(new CampaignLinkList(list, list.Count(x => x.NeedsLink)));
    }

    /// <summary>
    /// Calls, answer rate, drops at the greeting, leads from AI calls, AI cost and customers called twice or more for everything linked to one portal campaign.
    /// With the campaign's budget and its CRM leads, the cost per lead counts the AI: (budget + AI cost) ÷ (CRM leads + AI leads). The budget and CRM leads come from the Marketing page.
    /// </summary>
    public async Task<ServiceResult<LinkedCampaignNumbers>> LinkedAsync(Actor? actor, string linkedTo, int? days, DateOnly? from, DateOnly? to, decimal? budget, int? crmLeads, CancellationToken ct = default)
    {
        if (actor is null || !CanSee(actor)) return Deny<LinkedCampaignNumbers>(actor);
        if (string.IsNullOrWhiteSpace(linkedTo)) return ServiceResult<LinkedCampaignNumbers>.Fail(Failure.Invalid, "Say which campaign.");
        if (budget is < 0 || crmLeads is < 0) return ServiceResult<LinkedCampaignNumbers>.Fail(Failure.Invalid, "Budget and leads cannot be negative.");
        var period = AiCallPeriod.Resolve(clock.UtcNow, days, from, to);
        if (!period.IsOk) return ServiceResult<LinkedCampaignNumbers>.Fail(period.Error!.Value, period.Message!);
        var o = await links.OverridesAsync(ct);
        var mine = (await KnownAsync(ct)).Where(c => CampaignLinks.Of(c, o).Link.LinkedTo == linkedTo.Trim()).ToList();
        var (f, t) = period.Value;
        if (mine.Count == 0) return ServiceResult<LinkedCampaignNumbers>.Ok(new LinkedCampaignNumbers(linkedTo.Trim(), [], 0, null, 0, 0, 0, 0, null));

        // read the Overview as the CX manager would, so the numbers match it; the page's own access already decided who may ask
        var cx = new Actor(actor.UserId, actor.Email, RoleId.Cxmgr, null);
        decimal cost = 0; int callsN = 0, answered = 0, dropped = 0, leads = 0, attempted = 0;
        foreach (var c in mine)
        {
            var s = await calls.SummaryAsync(cx, 30, null, c, f, t, Enum.GetValues<CampaignKind>(), ct);
            if (!s.IsOk) return ServiceResult<LinkedCampaignNumbers>.Fail(s.Error!.Value, s.Message!);
            var v = s.Value!;
            callsN += v.Calls; answered += v.ByGroup.Answered; dropped += v.Drops.Within20s; leads += v.Leads; cost += v.Cost; attempted += v.Attempted;
        }
        double? rate = callsN > 0 ? Math.Round(100.0 * answered / callsN, 1) : null;
        var set = mine.ToHashSet();
        var rows = ContactRepeats.Rows(await touches.ListAsync(ct), new RepeatFilter(f, t, EnvScope.All, null, set.Contains));
        var twice = rows.Count(r => r.Total >= 2);
        decimal? cpl = budget is { } b && crmLeads is { } cl && cl > 0 ? Math.Round((b + cost) / (cl + leads), 2) : null;
        return ServiceResult<LinkedCampaignNumbers>.Ok(new LinkedCampaignNumbers(linkedTo.Trim(), mine, callsN, rate, dropped, leads, cost, twice, cpl));
    }
}


/// <summary>The setting for the AI campaigns inside the Marketing campaign menu: whether they show, and whether ones with no Marketing code yet show too. [Proposed]</summary>
public sealed record MarketingAiConfig(bool Show = true, bool IncludeUnlinked = true);

public interface IMarketingAiConfigSource { Task<MarketingAiConfig> CurrentAsync(CancellationToken ct = default); }

public sealed class SettingsMarketingAiConfigSource(ISettingsStore settings) : IMarketingAiConfigSource
{
    public async Task<MarketingAiConfig> CurrentAsync(CancellationToken ct = default)
    {
        if ((await settings.CurrentAsync(SettingKeys.MarketingAiCampaigns, ct))?.Value is not { ValueKind: JsonValueKind.Object } v) return new MarketingAiConfig();
        try { return v.Deserialize<MarketingAiConfig>(PsiJson.Create()) ?? new MarketingAiConfig(); }
        catch (JsonException) { return new MarketingAiConfig(); }
    }
}

public sealed class MarketingAiConfigValidator : ISettingValidator
{
    public bool Handles(string key) => key == SettingKeys.MarketingAiCampaigns;

    public string? Validate(JsonElement value, JsonElement? previous)
    {
        if (value.ValueKind != JsonValueKind.Object) return "The setting is an object with show and includeUnlinked.";
        foreach (var p in value.EnumerateObject())
        {
            if (p.Name is not ("show" or "includeUnlinked")) return $"'{p.Name}' is not part of this setting.";
            if (p.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return $"'{p.Name}' is on or off.";
        }
        return null;
    }
}

/// <summary>One BrightCall outbound campaign as the Marketing campaign menu shows it: its name, the Marketing code it belongs to (when linked) and the main readings.</summary>
public sealed record MarketingAiCampaignLine(
    string Name, string? MarketingCode, bool Linked, int Targeted, double? ProgressPct, int Calls, double? AnswerRatePct, double? GreetingDropPct,
    int Leads, decimal Cost, decimal? CostPerLead, int CustomersCalledTwiceOrMore);

public sealed record MarketingAiCampaigns(bool Shown, IReadOnlyList<MarketingAiCampaignLine> Campaigns, int Unlinked);

/// <summary>
/// The AI outbound campaigns inside the Marketing campaign menu and the Marketing audit (29 Nov): each BrightCall marketing campaign with its own name and
/// the main readings the Overview already has. A campaign with a Marketing code is the same row as that code's Marketing campaign; one without a code still
/// shows by its name, flagged as not linked, so nothing PSI dials is missing from Marketing.
/// </summary>
public sealed class MarketingAiCampaignService(IAiCallStore store, IContactTouchStore touches, ICampaignLinkSource links, IMarketingAiConfigSource config, AiCallService calls, IClock clock)
{
    private static bool CanSee(Actor a) => a.Role is RoleId.Cxmgr or RoleId.Cxteam || PageAccess.CanAccessPath(a.Role, "/settings/campaign-audit");

    public async Task<ServiceResult<MarketingAiCampaigns>> ListAsync(Actor? actor, int? days, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<MarketingAiCampaigns>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!CanSee(actor)) return ServiceResult<MarketingAiCampaigns>.Fail(Failure.Forbidden, "AI campaigns in Marketing are not open to your role.");
        var cfg = await config.CurrentAsync(ct);
        if (!cfg.Show) return ServiceResult<MarketingAiCampaigns>.Ok(new MarketingAiCampaigns(false, [], 0));
        var period = AiCallPeriod.Resolve(clock.UtcNow, days ?? 30, from, to);
        if (!period.IsOk) return ServiceResult<MarketingAiCampaigns>.Fail(period.Error!.Value, period.Message!);
        var (f, t) = period.Value;
        var o = await links.OverridesAsync(ct);
        var known = (await store.RowsAsync(ct)).Select(r => r.Campaign).Concat((await store.CampaignsAsync(ct)).Select(c => c.Campaign)).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
        // the Marketing menu has no environment scope of its own; read as the CX manager so the numbers match the Overview
        var cx = new Actor(actor.UserId, actor.Email, RoleId.Cxmgr, null);
        var all = await touches.ListAsync(ct);
        var lines = new List<MarketingAiCampaignLine>();
        foreach (var name in known)
        {
            var (l, _, _) = CampaignLinks.Of(name, o);
            if (l.Kind != CampaignKind.Marketing || (l.LinkedTo is null && !cfg.IncludeUnlinked)) continue;
            var s = await calls.SummaryAsync(cx, 30, null, name, f, t, [CampaignKind.Marketing], ct);
            if (!s.IsOk) return ServiceResult<MarketingAiCampaigns>.Fail(s.Error!.Value, s.Message!);
            var v = s.Value!;
            if (v.Calls == 0 && v.Targeted == 0) continue;
            var twice = ContactRepeats.Rows(all, new RepeatFilter(f, t, EnvScope.All, name, _ => true)).Count(r => r.Total >= 2);
            lines.Add(new MarketingAiCampaignLine(name, l.LinkedTo, l.LinkedTo is not null, v.Targeted, v.ProgressPct, v.Calls, v.AnswerRatePct, v.GreetingDropPct, v.Leads, v.Cost, v.CostPerLead, twice));
        }
        return ServiceResult<MarketingAiCampaigns>.Ok(new MarketingAiCampaigns(true, lines, lines.Count(x => !x.Linked)));
    }
}
