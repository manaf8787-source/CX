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
    /// <summary>29 Nov: gift settings ({ adminEmail }); 30 Nov: the CX manager, the Super admin and the Admin.</summary>
    public const string GiftSettings = "gift_settings";
    /// <summary>30 Nov: who is on leave ({ userId: { from, to?, byUserId? } }), the CX manager; the call list gives no new rows to them.</summary>
    public const string CxAway = "cx_away";
    /// <summary>30 Nov: the mystery shopper workflow ({ config, log }), the CX manager; the case service reads it.</summary>
    public const string ShopperWorkflow = "shopper_workflow";
    /// <summary>30 Nov: who is informed per product ({ productId: [{ userId, title }] }), the CX manager.</summary>
    public const string NoticeRecipients = "notice_recipients";
    /// <summary>30 Nov: who handles a case per product (edits over the decided defaults), the people who edit the escalation matrix.</summary>
    public const string ProductRouting = "product_routing";
    /// <summary>30 Nov: the integrations list (never a secret: only whether one is set and its last four characters), the Super admin and the Admin.</summary>
    public const string Integrations = "integrations";
    /// <summary>30 Nov: the branches and galleries a mystery shopper visit targets ([{ id, envId, name, kind, active }]), the CX manager. Shoppers do not read it.</summary>
    public const string MsBranches = "ms_branches";

    public static readonly IReadOnlyList<string> All = [Rules, CrmMapping, EscalationMatrix, AgentSettings, ReplyLibrary, SurveySets, CallSurveyRule, BrightcallMapping, CampaignLinks, MarketingAiCampaigns, HrPersonaThresholds, HrStageMap, ContactPolicy, HrSurveySettings, GiftSettings, CxAway, ShopperWorkflow, NoticeRecipients, ProductRouting, Integrations, MsBranches];

    public static bool IsKnown(string key) => All.Contains(key);

    /// <summary>Editors follow the same permission as the page. Rules and survey sets are the CX manager's [Proposed].</summary>
    public static bool CanEdit(string key, RoleId role) => key switch
    {
        CrmMapping => Permissions.CanEditCrmMapping(role),
        EscalationMatrix or ProductRouting => Permissions.CanEditEscalationMatrix(role),
        AgentSettings => Permissions.CanEditAgentSettings(role),
        ReplyLibrary => Permissions.CanEditReplyLibrary(role),
        Rules or SurveySets or CallSurveyRule or BrightcallMapping or CampaignLinks or MarketingAiCampaigns or CxAway or ShopperWorkflow or NoticeRecipients or MsBranches => role == RoleId.Cxmgr,
        GiftSettings => GiftService.ManagesInventory(role),
        HrPersonaThresholds or HrStageMap or HrSurveySettings => role is RoleId.Hrmgr or RoleId.Admin or RoleId.Useradmin,
        ContactPolicy or Integrations => role is RoleId.Admin or RoleId.Useradmin,
        _ => false,
    };

    /// <summary>Reading is open to every signed-in role, except the branch list, which shoppers do not read (30 Nov).</summary>
    public static bool CanRead(string key, RoleId role) => !(key == MsBranches && role == RoleId.Shopper);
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
        if (!SettingKeys.CanRead(key, actor.Role)) return ServiceResult<SettingVersion>.Fail(Failure.Forbidden, "This setting is not open to this role.");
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
        if (!SettingKeys.CanRead(key, actor.Role)) return ServiceResult<IReadOnlyList<SettingVersion>>.Fail(Failure.Forbidden, "This setting is not open to this role.");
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
            // 30 Nov: the branch list is logged from the version diff (branch added, switched on or off), one line per save
            : key == SettingKeys.MsBranches ? MsBranches.Diff(current?.Value, next.Value, next.Version)
            : new Bi($"Changed setting {key} (version {next.Version})", $"غيّر الإعداد {key} (النسخة {next.Version})");
        var page = key switch { SettingKeys.ContactPolicy => "/admin/contact-rules", SettingKeys.MsBranches => MsChecklistService.Path, _ => $"/settings/{key}" };
        await audit.RecordAsync(actor, kind, detail, page, ct);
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

/// <summary>
/// 30 Nov: the shape of the four small settings moved from the screens (shopper workflow, notice recipients, product routing, integrations),
/// and the one rule that matters most: an integration never carries a secret (an API key, token or password goes to the server's secret
/// store, never into a setting that every signed-in person can read).
/// </summary>
public sealed class ScreenSettingsValidator : ISettingValidator
{
    private static readonly string[] SecretNames = ["secret", "password", "apikey", "api_key", "token", "clientsecret", "client_secret", "privatekey", "private_key"];

    public bool Handles(string key) => key is SettingKeys.ShopperWorkflow or SettingKeys.NoticeRecipients or SettingKeys.ProductRouting or SettingKeys.Integrations;

    public string? Validate(JsonElement value, JsonElement? previous)
    {
        return value.ValueKind switch
        {
            JsonValueKind.Object when value.TryGetProperty("config", out var c) && c.ValueKind == JsonValueKind.Object => Workflow(c), // shopper workflow
            JsonValueKind.Object => Recipients(value) ?? null,
            JsonValueKind.Array => Integrations(value),
            _ => "This setting is an object or a list.",
        };
    }

    /// <summary>30 Nov: who proposes a case's actions is "agent" or "cx_team"; a version without the field reads as "agent".</summary>
    private static string? Workflow(JsonElement c) =>
        c.TryGetProperty("actionsProposedBy", out var p) && !(p.ValueKind == JsonValueKind.String && p.GetString() is "agent" or "cx_team")
            ? "actionsProposedBy is \"agent\" or \"cx_team\"." : null;

    private static string? Recipients(JsonElement v)
    {
        foreach (var p in v.EnumerateObject())
            if (p.Value.ValueKind == JsonValueKind.Array)
                foreach (var r in p.Value.EnumerateArray())
                    if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("userId", out var u) || u.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(u.GetString()))
                        return $"Every person informed for {p.Name} is a user from the directory.";
        return null;
    }

    private static string? Integrations(JsonElement v)
    {
        foreach (var row in v.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) return "Every integration is an entry with its fields.";
            if (!row.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String) return "Every integration needs an id.";
            foreach (var p in row.EnumerateObject())
                if (SecretNames.Contains(p.Name.ToLowerInvariant()) && p.Value.ValueKind == JsonValueKind.String && p.Value.GetString()!.Length > 0)
                    return $"{id.GetString()}: a secret is never kept here. Keep only whether one is set and its last four characters (secretHint).";
            if (row.TryGetProperty("secretHint", out var h) && h.ValueKind == JsonValueKind.String && h.GetString()!.Length > 8)
                return $"{id.GetString()}: the hint is the last four characters only.";
        }
        return null;
    }
}
