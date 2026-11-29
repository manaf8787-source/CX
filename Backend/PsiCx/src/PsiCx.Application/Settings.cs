using System.Text.Json;
using PsiCx.Domain;
using PsiCx.Rules.Access;

namespace PsiCx.Application;

/// <summary>Storage of setting versions. The append is atomic: it succeeds only when the version is the next one.</summary>
public interface ISettingsStore
{
    Task<SettingVersion?> CurrentAsync(string key, CancellationToken ct = default);
    Task<IReadOnlyList<SettingVersion>> HistoryAsync(string key, CancellationToken ct = default);
    Task<bool> TryAppendAsync(SettingVersion next, CancellationToken ct = default);
}

/// <summary>The settings the portal keeps, and who may change each. Reading is open to every signed-in role.</summary>
public static class SettingKeys
{
    public const string Rules = "rules";
    public const string CrmMapping = "crm_mapping";
    public const string EscalationMatrix = "escalation_matrix";
    public const string AgentSettings = "agent_settings";
    public const string ReplyLibrary = "reply_library";
    public const string SurveySets = "survey_sets";
    public const string CallSurveyRule = "call_survey_rule";
    public const string BrightcallMapping = "brightcall_mapping";
    public const string CampaignLinks = "campaign_links";
    public const string MarketingAiCampaigns = "marketing_ai_campaigns";
    public const string HrPersonaThresholds = "hr_persona_thresholds";
    public const string HrStageMap = "hr_stage_map";
    /// <summary>29 Nov: the survey contact policy (Survey-Contact-Policy-Backend-Spec.md part A), Super admin and Admin only.</summary>
    public const string ContactPolicy = "contact_policy";
    /// <summary>29 Nov: employee survey settings ({ hrMaxPerMonth }), the HR director and the two admins.</summary>
    public const string HrSurveySettings = "hr_survey_settings";
    /// <summary>29 Nov: gift settings ({ adminEmail }), the CX manager.</summary>
    public const string GiftSettings = "gift_settings";

    public static readonly IReadOnlyList<string> All = [Rules, CrmMapping, EscalationMatrix, AgentSettings, ReplyLibrary, SurveySets, CallSurveyRule, BrightcallMapping, CampaignLinks, MarketingAiCampaigns, HrPersonaThresholds, HrStageMap, ContactPolicy, HrSurveySettings, GiftSettings];

    public static bool IsKnown(string key) => All.Contains(key);

    /// <summary>Editors follow the same permission as the page. Rules and survey sets are the CX manager's [Proposed].</summary>
    public static bool CanEdit(string key, RoleId role) => key switch
    {
        CrmMapping => Permissions.CanEditCrmMapping(role),
        EscalationMatrix => Permissions.CanEditEscalationMatrix(role),
        AgentSettings => Permissions.CanEditAgentSettings(role),
        ReplyLibrary => Permissions.CanEditReplyLibrary(role),
        Rules or SurveySets or CallSurveyRule or BrightcallMapping or CampaignLinks or MarketingAiCampaigns or GiftSettings => role == RoleId.Cxmgr,
        HrPersonaThresholds or HrStageMap or HrSurveySettings => role is RoleId.Hrmgr or RoleId.Admin or RoleId.Useradmin,
        ContactPolicy => role is RoleId.Admin or RoleId.Useradmin,
        _ => false,
    };
}

/// <summary>Runs after a setting version is saved (for example the persona thresholds recompute every persona).</summary>
public interface ISettingChangeHook
{
    bool Handles(string key);
    Task OnChangedAsync(string key, CancellationToken ct = default);
}

public sealed class SettingsService(ISettingsStore store, AuditService audit, IClock clock, IEnumerable<ISettingValidator>? validators = null, IEnumerable<ISettingChangeHook>? hooks = null)
{
    /// <summary>1 MiB of JSON per version is far more than any of these needs.</summary>
    public const int MaxJsonBytes = 1_048_576;

    public async Task<ServiceResult<SettingVersion>> GetAsync(Actor? actor, string key, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<SettingVersion>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!SettingKeys.IsKnown(key)) return ServiceResult<SettingVersion>.Fail(Failure.NotFound, $"Unknown setting '{key}'.");
        var current = await store.CurrentAsync(key, ct);
        return current is null
            ? ServiceResult<SettingVersion>.Fail(Failure.NotFound, $"Setting '{key}' has no saved version yet; the defaults apply.")
            : ServiceResult<SettingVersion>.Ok(current);
    }

    /// <summary>Newest first.</summary>
    public async Task<ServiceResult<IReadOnlyList<SettingVersion>>> HistoryAsync(Actor? actor, string key, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<IReadOnlyList<SettingVersion>>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!SettingKeys.IsKnown(key)) return ServiceResult<IReadOnlyList<SettingVersion>>.Fail(Failure.NotFound, $"Unknown setting '{key}'.");
        var all = await store.HistoryAsync(key, ct);
        return ServiceResult<IReadOnlyList<SettingVersion>>.Ok(all.OrderByDescending(v => v.Version).ToList());
    }

    /// <summary>Saves the next version. <paramref name="expectedVersion"/> is the version the editor was looking at (0 when none): a stale edit is refused, never merged.</summary>
    public async Task<ServiceResult<SettingVersion>> PutAsync(Actor? actor, string key, JsonElement value, int expectedVersion, string? note, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<SettingVersion>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!SettingKeys.IsKnown(key)) return ServiceResult<SettingVersion>.Fail(Failure.NotFound, $"Unknown setting '{key}'.");
        if (!SettingKeys.CanEdit(key, actor.Role)) return ServiceResult<SettingVersion>.Fail(Failure.Forbidden, "This role cannot change this setting.");
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return ServiceResult<SettingVersion>.Fail(Failure.Invalid, "A setting needs a value.");
        if (value.GetRawText().Length > MaxJsonBytes) return ServiceResult<SettingVersion>.Fail(Failure.Invalid, "The value is too large.");

        var current = await store.CurrentAsync(key, ct);
        var currentVersion = current?.Version ?? 0;
        if (expectedVersion != currentVersion)
            return ServiceResult<SettingVersion>.Fail(Failure.Conflict, $"Someone saved version {currentVersion} since you opened it (you had {expectedVersion}). Reload and apply your change again.");

        foreach (var v in validators ?? [])
            if (v.Handles(key) && v.Validate(value, current?.Value) is { } problem)
                return ServiceResult<SettingVersion>.Fail(Failure.Invalid, problem);

        var next = new SettingVersion(key, currentVersion + 1, value.Clone(), clock.UtcNow, actor.UserId, actor.Role, note);
        if (!await store.TryAppendAsync(next, ct))
            return ServiceResult<SettingVersion>.Fail(Failure.Conflict, "Someone saved at the same moment. Reload and apply your change again.");

        // 29 Nov: the persona thresholds have their own audit kind; a stage-map change is logged as an edit of an HR SLA rule setup.
        var kind = key switch
        {
            SettingKeys.HrPersonaThresholds => AuditKind.HrPersonaThresholdsChanged, SettingKeys.HrStageMap => AuditKind.HrSlaRuleEdited,
            SettingKeys.ContactPolicy => AuditKind.ContactPolicyChanged, _ => AuditKind.Action,
        };
        // 29 Nov: the contact rules are logged with a readable diff (spec part A, section 5)
        var detail = key == SettingKeys.ContactPolicy && ContactPolicyJson.Read(next.Value) is { } after
            ? new Bi($"Contact rules version {next.Version}: {PsiCx.Rules.ContactPolicyRules.Diff(ContactPolicyJson.Read(current?.Value), after)}",
                     $"قواعد التواصل النسخة {next.Version}: {PsiCx.Rules.ContactPolicyRules.Diff(ContactPolicyJson.Read(current?.Value), after)}")
            : new Bi($"Changed setting {key} (version {next.Version})", $"غيّر الإعداد {key} (النسخة {next.Version})");
        await audit.RecordAsync(actor, kind, detail, key == SettingKeys.ContactPolicy ? "/admin/contact-rules" : $"/settings/{key}", ct);
        foreach (var h in hooks ?? []) if (h.Handles(key)) await h.OnChangedAsync(key, ct);
        return ServiceResult<SettingVersion>.Ok(next);
    }

    /// <summary>Puts an older version's value back as a new version (history is kept, nothing is deleted).</summary>
    public async Task<ServiceResult<SettingVersion>> RestoreAsync(Actor? actor, string key, int version, int expectedVersion, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<SettingVersion>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!SettingKeys.IsKnown(key)) return ServiceResult<SettingVersion>.Fail(Failure.NotFound, $"Unknown setting '{key}'.");
        if (!SettingKeys.CanEdit(key, actor.Role)) return ServiceResult<SettingVersion>.Fail(Failure.Forbidden, "This role cannot change this setting.");
        var old = (await store.HistoryAsync(key, ct)).FirstOrDefault(v => v.Version == version);
        if (old is null) return ServiceResult<SettingVersion>.Fail(Failure.NotFound, $"Setting '{key}' has no version {version}.");
        return await PutAsync(actor, key, old.Value, expectedVersion, $"Restored from version {version}", ct);
    }
}
