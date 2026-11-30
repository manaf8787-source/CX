using System.Text.Json;

namespace PsiCx.Domain;

/// <summary>Mystery shopper checklist builder (29 Nov). Contract: src/data/msBuilder.ts. Wire format: camelCase fields, snake_case enum values.</summary>
public enum MsChannel { Digital, Phone, Branch, Email, App, Viewing }

public enum MsStatus { Draft, Pending, Published, SentBack, Retired }

public enum MsQuestionType { Single, Multi, Dropdown, Yesno, Rating, Text, File }

public enum MsAccept { Photo, Document, Audio }

public enum MsDelivery { WaFlow, WaLink, SmsLink, EmailLink, Portal }

/// <summary>30 Nov: the CX side reviews a submitted visit: approved (final) or returned to the shopper to complete again.</summary>
public enum MsAssignmentStatus { Sent, InProgress, Submitted, Approved, Returned }

/// <summary>Either language may be left out (at least one is needed); the service stores a missing one as empty text.</summary>
public sealed record MsOption(string Id, string? LabelEn, string? LabelAr, int Score, bool Fails);

/// <summary>The parent is an earlier yes/no question (option ids "yes", "no") or a question with options.</summary>
public sealed record MsShowIf(string QuestionId, IReadOnlyList<string> OptionIds);

public sealed record MsQuestion(
    string? Id, int Position, string? TextEn, string? TextAr, MsQuestionType Type,
    IReadOnlyList<MsOption>? Options, int Weight, bool Critical, bool Required, MsShowIf? ShowIf,
    IReadOnlyList<MsAccept>? Accept, string? StandardId);

public sealed record MsChecklist(
    string Id, string FamilyId, int Version, string NameEn, string NameAr, ProductId Product, MsChannel Channel, MsStatus Status,
    string CreatedBy, DateTimeOffset CreatedAt, string? SubmittedBy, DateTimeOffset? SubmittedAt,
    string? DecidedBy, DateTimeOffset? DecidedAt, string? Note, IReadOnlyList<MsQuestion> Questions);

/// <summary>A scenario the shopper plays out. Approved like a checklist; a published scenario is changed by copying it.</summary>
public sealed record MsScenario(
    string Id, string TitleEn, string TitleAr, string TestsEn, string TestsAr, MsChannel Channel, MsStatus Status,
    string CreatedBy, DateTimeOffset CreatedAt, string? SubmittedBy, DateTimeOffset? SubmittedAt,
    string? DecidedBy, DateTimeOffset? DecidedAt, string? Note);

/// <summary>What the CX side types into the builder (a draft is saved as it is, without validation).</summary>
public sealed record MsChecklistInput(string? NameEn, string? NameAr, ProductId Product, MsChannel Channel, IReadOnlyList<MsQuestion>? Questions);

public sealed record MsScenarioInput(string? TitleEn, string? TitleAr, string? TestsEn, string? TestsAr, MsChannel Channel);

/// <summary>
/// A task sent to a shopper. It keeps the checklist version it was sent with, so a later version never changes a past result.
/// 30 Nov (owner): every visit carries where it happens: the environment (wire value: dub, auh, ast, ai), the product tested (re, af) and,
/// for an in-person channel, the branch or gallery from the setting ms_branches. A row moved from the old collection may have an empty
/// environment until the CX manager fixes it. <see cref="BranchName"/> is never stored: the service fills it from ms_branches when it reads.
/// </summary>
public sealed record MsAssignment(
    string Id, string ChecklistId, string? ScenarioId, string ShopperId, DateTimeOffset DueAt, MsDelivery Delivery, string? TokenHash, DateTimeOffset? TokenExpiresAt,
    MsAssignmentStatus Status, DateTimeOffset CreatedAt, string CreatedBy, DateTimeOffset? SubmittedAt, int? Score, bool CriticalFailure, IReadOnlyList<string>? CriticalQuestionIds, string? Severity,
    string EnvId = "", string Product = "", string? BranchId = null, Bi? BranchName = null,
    string? ReviewNote = null, string? ReviewedBy = null, DateTimeOffset? ReviewedAt = null);

public sealed record MsAnswer(string AssignmentId, string QuestionId, JsonElement Value, DateTimeOffset AnsweredAt);
