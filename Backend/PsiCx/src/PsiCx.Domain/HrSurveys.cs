using System.Text.Json;

namespace PsiCx.Domain;

/// <summary>
/// Internal employee surveys (29 Nov, owner; Survey-Contact-Policy-Backend-Spec.md part B). Same JSON shape as HrSurvey in
/// React-Frontend/src/data/hrSurveys.ts (questions reuse the mystery-shopper question model without scoring; extra fields are ignored).
/// </summary>
public enum HrSurveyStatus { Draft, Scheduled, Live, Closed }
public enum HrSurveyChannel { OdooLinks, Email, Whatsapp, Sms, Qr }
public enum HrSurveyQuestionType { Single, Multi, Dropdown, Yesno, Rating, Text }
public enum HrCustomerFacing { All, Yes, No }

public sealed record HrSurveyOption(string Id, Bi Label);
public sealed record HrSurveyQuestion(string Id, Bi Text, HrSurveyQuestionType Type, IReadOnlyList<HrSurveyOption>? Options, bool Required, MsShowIf? ShowIf);

/// <summary>Empty lists mean everyone. Departments and jobs are the Odoo ids as text.</summary>
public sealed record HrAudience(IReadOnlyList<EnvId> Envs, IReadOnlyList<string> Departments, IReadOnlyList<string> Jobs, HrCustomerFacing CustomerFacing, int MinTenureDays);

public sealed record HrSurvey(
    string Id, Bi Title, Bi Intro, HrSurveyStatus Status, bool Anonymous, int MinGroup, IReadOnlyList<HrSurveyQuestion> Questions,
    HrAudience Audience, IReadOnlyList<HrSurveyChannel> Channels, DateOnly OpensOn, DateOnly ClosesOn, IReadOnlyList<int> RemindDaysBefore,
    string CreatedBy, DateTimeOffset CreatedAt, DateTimeOffset? LaunchedAt = null, DateTimeOffset? ClosedAt = null,
    int Recipients = 0, string? CopiedFrom = null);

/// <summary>Frozen at launch. The token is stored only as a hash. Unique per survey and employee (the id is survey|employee).</summary>
public sealed record HrSurveyRecipient(
    string Id, string SurveyId, string EmployeeRef, string TokenHash, DateTimeOffset? SentAt, IReadOnlyList<DateTimeOffset> RemindedAt,
    DateTimeOffset? AnsweredAt, bool Removed = false);

/// <summary>
/// One answer per employee: the id is survey|key, so a second insert is refused by the database. For an anonymous survey the key is a
/// keyed hash of the employee and EmployeeRef is empty; the slices (environment, department, job, customer-facing) stay for group results.
/// </summary>
public sealed record HrSurveyResponse(
    string Id, string SurveyId, string? EmployeeRef, DateTimeOffset SubmittedAt, HrSurveyChannel Channel, IReadOnlyDictionary<string, JsonElement> Answers,
    EnvId EnvId, string Department, string Job, bool CustomerFacing);
