using System.Data.Common;

namespace PsiCx.Infrastructure.Postgres;

/// <summary>
/// The database layout. One table per business entity, all with the same columns:
/// id (primary key), grp (a grouping key such as the setting key or the call id), seq (insertion order), data (the JSON of the record).
/// Created with CREATE TABLE IF NOT EXISTS, so starting the API on an empty database builds everything and starting it again changes nothing.
/// [Proposed] Real columns can be added per table later (the JSON stays the source of truth) once reporting needs them.
/// </summary>
public static class PgSchema
{
    /// <summary>Table, what it holds.</summary>
    public static readonly (string Table, string Holds)[] Tables =
    [
        ("psi_settings", "Every versioned setting (12 keys); group = the key, id = key|version"),
        ("psi_audit", "Audit log (append only)"),
        ("psi_users", "Portal users and invitations"),
        ("psi_custom_roles", "Custom roles and their screen access"),
        ("psi_signals", "Signals (complaints, low scores, breaches, public mentions, legal)"),
        ("psi_fixes", "Corrective actions"),
        ("psi_investigations", "Investigations requested from a pattern"),
        ("psi_shopper_cases", "Mystery shopper cases and their workflow steps"),
        ("psi_survey_invitations", "Survey invitations per person, all products (contact policy)"),
        ("psi_survey_send_log", "Every survey candidate, sent or skipped, with the reason"),
        ("psi_survey_app_answers", "In-app survey answer ids (idempotency)"),
        ("psi_hr_surveys", "Employee surveys built by the HR director"),
        ("psi_hr_survey_recipients", "Employee survey recipients; group = the survey"),
        ("psi_hr_survey_responses", "Employee survey answers, one per employee; group = the survey"),
        ("psi_notifications", "In-app notifications; group = the person"),
        ("psi_weekly_sample", "The AI team's weekly sample with the verdicts; group = the ISO week"),
        ("psi_supervisor_tests", "Supervisor tests made from wrong verdicts"),
        ("psi_close_loop", "The close-the-loop call list; group = the environment"),
        ("psi_product_events", "Events sent by product apps (PSI Wallet first); id = product|event id, group = the product"),
        ("psi_survey_responses", "Survey answers (NPS, CSAT, CES)"),
        ("psi_call_surveys", "Call survey queue; group = the call id (unique)"),
        ("psi_ai_daily_rows", "AI call centre daily rows; group = the day"),
        ("psi_ai_daily_extras", "AI call centre drop buckets and sentiment per day; group = the day"),
        ("psi_ai_campaigns", "AI campaign totals"),
        ("psi_ai_events", "AI call events; group = the call id (unique)"),
        ("psi_contact_touches", "Campaign contact touches for the repeat rule; id = the touch key"),
        ("psi_gift_items", "Gift catalogue"),
        ("psi_stock_moves", "Gift stock movements"),
        ("psi_gifts", "Gift requests"),
        ("psi_ms_checklists", "Mystery shopper checklists (with their questions)"),
        ("psi_ms_scenarios", "Mystery shopper scenarios"),
        ("psi_ms_assignments", "Mystery shopper assignments"),
        ("psi_ms_answers", "Mystery shopper answers; group = the assignment"),
        ("psi_hr_departments", "HR departments (Odoo)"),
        ("psi_hr_jobs", "HR jobs (Odoo)"),
        ("psi_hr_employees", "HR employees"),
        ("psi_hr_env_moves", "HR environment moves"),
        ("psi_hr_kpis", "HR KPI catalogue"),
        ("psi_hr_kpi_scores", "HR KPI scores per employee and period"),
        ("psi_hr_skill_targets", "HR skill targets per job"),
        ("psi_hr_employee_skills", "HR employee skill levels"),
        ("psi_hr_events", "HR events for the SLA rules"),
        ("psi_hr_sla_rules", "HR SLA rules"),
        ("psi_hr_sla_results", "HR SLA results; group = the rule"),
        ("psi_hr_cycles", "HR appraisal cycles"),
        ("psi_hr_appraisals", "HR appraisals"),
        ("psi_hr_cases", "HR lifecycle cases"),
        ("psi_hr_steps", "HR lifecycle steps"),
        ("psi_hr_personas", "HR persona rows (replaced on every recompute)"),
        ("psi_hr_sync_log", "HR last sync per Odoo/CRM model"),
        ("psi_meta", "Small single values (last refresh times)"),
        ("psi_propx_events", "PropX events as received (idempotent on event_id), 29 Nov"),
        ("psi_propx_requests", "PropX maintenance requests with stage history and sign-offs"),
        ("psi_propx_records", "PropX inspections, deposits and planned maintenance visits; group = kind"),
        ("psi_propx_surveys", "PropX surveys S1 to S6b, one per person; group = contact id"),
        ("psi_propx_suppressions", "People not to be surveyed (collection, legal, eviction, violation); group = contact id"),
        ("psi_propx_sendlog", "Every PropX survey send and skip with the reason; group = contact id"),
        ("psi_collections", "Screen data with no engine yet, kept in the screens' own shape; id = collection name (29 Nov)"),
    ];

    /// <summary>The statements that build the database. Safe to run any number of times.</summary>
    public static IReadOnlyList<string> Statements()
    {
        var list = new List<string>();
        foreach (var (t, holds) in Tables)
        {
            list.Add($"CREATE TABLE IF NOT EXISTS {t} (id text PRIMARY KEY, grp text NOT NULL DEFAULT '', seq bigserial, data jsonb NOT NULL, updated_at timestamptz NOT NULL DEFAULT now())");
            list.Add($"CREATE INDEX IF NOT EXISTS ix_{t}_grp ON {t} (grp)");
            list.Add($"CREATE INDEX IF NOT EXISTS ix_{t}_seq ON {t} (seq)");
            list.Add($"COMMENT ON TABLE {t} IS '{holds.Replace("'", "''")}'");
        }
        list.Add("CREATE TABLE IF NOT EXISTS psi_counters (name text PRIMARY KEY, value bigint NOT NULL)");
        list.Add("CREATE UNIQUE INDEX IF NOT EXISTS ux_psi_users_email ON psi_users ((data->>'email'))");
        list.Add("CREATE INDEX IF NOT EXISTS ix_psi_users_token ON psi_users ((data->>'inviteTokenHash'))");
        list.Add("CREATE INDEX IF NOT EXISTS ix_psi_audit_user ON psi_audit ((data->>'userId'))");
        list.Add("CREATE UNIQUE INDEX IF NOT EXISTS ux_psi_call_surveys_call ON psi_call_surveys (grp)");
        list.Add("CREATE UNIQUE INDEX IF NOT EXISTS ux_psi_ai_events_call ON psi_ai_events (grp)");
        list.Add("CREATE INDEX IF NOT EXISTS ix_psi_ms_assignments_token ON psi_ms_assignments ((data->>'tokenHash'))");
        // 30 Nov: visits are listed per environment (the environment manager sees their own)
        list.Add("CREATE INDEX IF NOT EXISTS ix_psi_ms_assignments_env ON psi_ms_assignments ((data->>'envId'))");
        return list;
    }

    /// <summary>The whole script as one text (the same that is checked in as db/schema.sql).</summary>
    public static string Script() => string.Join(";\n", Statements()) + ";\n";

    public static async Task ApplyAsync(DbDataSource db, CancellationToken ct = default)
    {
        foreach (var sql in Statements())
        {
            await using var cmd = db.CreateCommand(sql);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }
}
