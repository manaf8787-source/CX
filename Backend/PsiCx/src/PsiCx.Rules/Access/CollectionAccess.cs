using PsiCx.Domain;

namespace PsiCx.Rules.Access;

/// <summary>
/// The portal's collections: data that has no engine of its own yet (customers, interactions, personas, AI readings, VoC, the
/// mystery shopper register, the L&amp;D and glossary lists) and the small shared stores the prototype kept in the browser
/// (gift register, reply library, product routing...). Each one is kept as it is, in the same shape the screens read.
/// When an integration or an engine takes one over (the CRM for customers, the AI team for readings), its name leaves this list.
/// Who may read and write: [Proposed] (29 Nov). Pages keep their own access rules on top of this.
/// </summary>
public static class CollectionAccess
{
    /// <summary>Sample-data collections: the frontend's MOCK_X_Y becomes "x-y".</summary>
    public static readonly IReadOnlySet<string> Data = new HashSet<string>(StringComparer.Ordinal)
    {
        "persons", "agent-directory", "interactions", "effort-summaries", "patterns", "corrective-actions", "corrective-rationales", "shopper-cases",
        "ai-insights", "investigations", "handoffs", "detractor-call-items", "personas", "campaign-recommendations",
        "survey-triggers", "lead-funnel", "product-survey-moments", "ai-journey-readings", "ai-campaigns", "weekly-sample",
        "weekly-sample-size", "supervisor-tests", "agent-activity", "standards", "ms-checklists", "ms-scenarios", "ms-shoppers",
        "ms-assignments", "voc-detail", "voc-rows", "voc-comments", "rules-config", "ai-access-matrix", "ld-requests", "hr-pool",
        "glossary-terms", "feeds", "mapping", "matrix", "question-sets",
    };

    /// <summary>Shared stores: the browser key psicx.someKey becomes "store-somekey".</summary>
    public static readonly IReadOnlySet<string> Stores = new HashSet<string>(StringComparer.Ordinal)
    {
        "store-customroles", "store-gifts", "store-maintevaluations", "store-marketingaudit",
        "store-surveysets", "store-surveycampaigns", "store-surveycampaignsseeded", "store-callassignments", "store-away",
        "store-agentsettings", "store-noticerecipients", "store-productrouting", "store-replylibrary", "store-shopperworkflow",
        "store-shoppercases", "store-integrations", "store-hrslarules", "store-hrstagemap", "store-brightcallmapping",
        "store-callsurveyrule", "store-campaignlinks", "store-msbuilder", "store-msbranches",
    };

    private static readonly HashSet<string> HrOnly = new(StringComparer.Ordinal) { "hr-pool", "store-hrslarules", "store-hrstagemap" };

    public static bool IsKnown(string name) => Data.Contains(name) || Stores.Contains(name);

    /// <summary>
    /// 29 Nov (owner): the HR officer has few privileges: the mystery shopper cases (to work the HR referrals), the workflow settings
    /// they follow, and the rules and glossary every page needs. Nothing else is sent to their browser.
    /// </summary>
    private static readonly HashSet<string> HrOfficerReads = new(StringComparer.Ordinal)
    {
        "shopper-cases", "store-shoppercases", "store-shopperworkflow", "rules-config", "glossary-terms",
    };
    private static readonly HashSet<string> HrOfficerWrites = new(StringComparer.Ordinal) { "shopper-cases", "store-shoppercases" };

    private static bool IsHr(RoleId r) => r is RoleId.Hrmgr or RoleId.Hrspec or RoleId.Admin or RoleId.Useradmin;

    /// <summary>External shoppers read nothing here; HR data stays with the HR roles and the two admins. (The audit trail is not a collection: it has its own append-only log, /api/v1/audit.)</summary>
    public static bool CanRead(string name, RoleId role)
    {
        if (!IsKnown(name) || role == RoleId.Shopper) return false;
        if (role == RoleId.Hrofficer) return HrOfficerReads.Contains(name);
        if (HrOnly.Contains(name)) return IsHr(role);
        return true;
    }

    /// <summary>Heads and C-level are informed only, so they write nothing.</summary>
    public static bool CanWrite(string name, RoleId role)
    {
        if (!IsKnown(name) || role is RoleId.Shopper or RoleId.Exec) return false;
        if (role == RoleId.Hrofficer) return HrOfficerWrites.Contains(name);
        if (HrOnly.Contains(name)) return IsHr(role);
        return true;
    }
}
