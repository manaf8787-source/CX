namespace PsiCx.Domain;

// HR performance from Odoo and the adjustable HR SLAs (spec of 29 Nov). Everything here is synced from Odoo and read-only,
// except the SLA rules, the persona thresholds and the stage map, which HR keeps in the portal.

public enum HrKpiType { Quantitative, SoftSkill }
public enum HrKpiCycle { Monthly, Quarterly, HalfYear, Yearly }
public enum HrKpiSource { Odoo, Excel, NotRecorded }

public enum SlaArea { Ivr, Recruitment, Onboarding, Exit, Requests }
public enum SlaUnit { WorkingDays, Hours }
public enum SlaStatus { Met, Breached, OnTrack, AtRisk, Overdue }

public enum AppraisalStatus { NotStarted, SelfReview, ManagerReview, Done }
public enum LifecycleKind { Onboarding, Exit }
public enum LifecycleOwner { Hr, It, Manager, Finance }

public sealed record HrDepartment(int Id, EnvId EnvId, string NameEn, string NameAr, int? ParentId, bool CustomerFacing);
public sealed record HrJob(int Id, EnvId EnvId, string NameEn, string NameAr, int DepartmentId);

/// <summary>Shown by reference and job, never by name.</summary>
public sealed record HrEmployee(
    string Ref, EnvId EnvId, int DepartmentId, int JobId, string? ManagerRef, bool CustomerFacing, DateOnly JoinedOn, bool Active, DateOnly? DepartedOn);

public sealed record HrEnvMove(string EmployeeRef, EnvId From, EnvId To, DateOnly On);

public sealed record HrKpi(
    int Id, int JobId, string NameEn, string NameAr, HrKpiType Type, decimal Weight, string? Objective, decimal? Target, string? Unit,
    bool HigherIsBetter, HrKpiCycle Cycle, HrKpiSource Source);

/// <summary>EnvId is the employee's environment at that period, so a move does not rewrite history.</summary>
public sealed record HrKpiScore(string EmployeeRef, int KpiId, EnvId EnvId, string Period, decimal Actual, decimal Score, HrKpiSource Source);

public sealed record HrSkillTarget(int JobId, int SkillId, string SkillName, int Level);
public sealed record HrEmployeeSkill(string EmployeeRef, int SkillId, int Level);

/// <summary>One event of a record (an IVR request, an applicant, a hire, a leaver, an HR request) from the events feed.</summary>
public sealed record HrEvent(string RecordId, SlaArea Area, EnvId EnvId, string? Type, string EventId, DateTimeOffset At, string Source);

public sealed record HrSlaRule(
    string Id, string NameEn, string NameAr, SlaArea Area, string StartEvent, string EndEvent, decimal Target, SlaUnit Unit, int WarnPct,
    IReadOnlyList<EnvId> Envs, IReadOnlyList<string> RequestTypes, bool Active, string UpdatedBy, DateTimeOffset UpdatedAt, int Version);

/// <summary>Input of a new or edited rule (the frontend's SlaRuleInput).</summary>
public sealed record HrSlaRuleInput(
    string NameEn, string NameAr, SlaArea Area, string StartEvent, string EndEvent, decimal Target, SlaUnit Unit, int WarnPct,
    IReadOnlyList<EnvId>? Envs, IReadOnlyList<string>? RequestTypes, bool Active = true);

public sealed record HrSlaResult(
    string RuleId, int RuleVersion, string RecordId, EnvId EnvId, SlaArea Area, string? Type, SlaStatus Status, decimal Value, DateTimeOffset? ClosedAt, DateTimeOffset EvaluatedAt);

public sealed record HrAppraisalCycle(string Id, string Name, DateOnly? StartsOn, DateOnly Deadline);
public sealed record HrAppraisal(string EmployeeRef, string CycleId, EnvId EnvId, string? ManagerRef, AppraisalStatus Status, int? Rating);

public sealed record HrLifecycleCase(string Id, LifecycleKind Kind, string EmployeeRef, EnvId EnvId, int JobId, DateOnly KeyDate);
public sealed record HrLifecycleStep(string CaseId, string StepId, LifecycleOwner Owner, bool CustomerImpact, DateOnly? DoneOn);

public sealed record HrPersonaRow(string EmployeeRef, string PersonaId, decimal? Results, decimal? Skills, decimal? Trend, DateTimeOffset ComputedAt);

/// <summary>Which Odoo model was synced last, and how many records it holds.</summary>
public sealed record HrSyncEntry(string Model, string Label, int Count, DateTimeOffset? LastSync);

public sealed record HrKpiUpload(
    string Id, string FileName, string Period, IReadOnlyList<int> KpiIds, int Rows, int Rejected, string UploadedBy, DateTimeOffset UploadedOn);
