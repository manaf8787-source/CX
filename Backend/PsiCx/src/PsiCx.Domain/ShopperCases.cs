namespace PsiCx.Domain;

/// <summary>
/// A mystery shopper case (29 Nov: moved from the browser's collection to the server). Same shape as ShopperCase in
/// React-Frontend/src/types/domain.ts. Titles, never names, on the record (NFR-2). `Rev` counts the saved steps, so two people at once
/// cannot overwrite each other.
/// 30 Nov: a case opened by a visit records who proposes its actions (<c>ActionsProposedBy</c>) and stays with the CX side until its
/// actions are checked (<c>ActionsReady</c> false): by the CX manager's review, or by a CX team member when the review is switched off.
/// Older cases have neither field and behave as before.
/// </summary>
public enum ShopperCaseStatus { Open, Triaged, OwnerDecision, HrReview, Closed }
public enum ShopperActionKind { Training, Coaching, Process, Hr, Facility }
public enum ShopperDecision { Pending, Confirmed, Modified, Rejected }
public enum ShopperDelivery { Owner, Ld }
public enum ShopperLdStatus { Requested, Scheduled, Done }
public enum ShopperHrStatus { Referred, Done }
public enum ShopperEvidenceKind { Recording, Photo, Form, Chat }

/// <summary>The L&amp;D leg of a training: requested by the owner, scheduled by L&amp;D (date, note), then done.</summary>
public sealed record ShopperLd(ShopperLdStatus Status, string? Date = null, string? Note = null, string? By = null, DateTimeOffset? At = null);

/// <summary>An approved HR referral, or an action the owner escalated to HR (attitude or conduct): with the HR officer until done.</summary>
public sealed record ShopperHr(ShopperHrStatus Status, DateTimeOffset At, string? By = null, DateTimeOffset? DoneAt = null, bool? Escalated = null);

/// <summary>
/// 30 Nov: <see cref="ProposedBy"/> is "agent" (drafted by the AI agent from the failed items) or "cx_team" (written by the CX team);
/// <see cref="EditedBy"/> is the CX team member who last changed a drafted action during the CX review. Both are absent on older cases.
/// </summary>
public sealed record ShopperAction(
    int N, Bi Text, ShopperDecision Decision, ShopperActionKind? Kind = null, Bi? Why = null,
    string? DecisionNote = null, string? PlannedFor = null, string? DecidedBy = null, DateTimeOffset? DecidedAt = null,
    DateTimeOffset? DoneAt = null, string? DoneNote = null, ShopperDelivery? DeliveredBy = null, ShopperLd? Ld = null, ShopperHr? Hr = null,
    string? ProposedBy = null, string? EditedBy = null);

public sealed record ShopperVisitItem(Bi Label, bool Pass, Bi? Note = null);
public sealed record ShopperEvidence(ShopperEvidenceKind Kind, Bi Label, string? Url = null);
public sealed record ShopperVisit(string Date, Bi Where, Bi Channel, Bi Staff, Bi Scenario, Bi ShopperNote, IReadOnlyList<ShopperVisitItem> Items, IReadOnlyList<ShopperEvidence> Evidence);
public sealed record ShopperCxReview(string By, DateTimeOffset At, string? Note = null, bool? Returned = null);

public sealed record ShopperCase(
    string Id, Severity Severity, string AssignmentId, ProductId Product, string Environment, EnvId EnvId,
    DateTimeOffset OpenedAt, DateTimeOffset RespondDueAt, DateTimeOffset ResolveDueAt, ShopperCaseStatus Status,
    IReadOnlyList<ShopperAction> ProposedActions, string Category, double VisitScorePct, string OwnerTitle, bool IsConductIssue,
    DateTimeOffset? RespondedAt = null, DateTimeOffset? ClosedAt = null, ShopperVisit? Visit = null, ShopperCxReview? CxReview = null,
    int Rev = 0, string? ActionsProposedBy = null, bool? ActionsReady = null);
