using System.Text.Json;

namespace PsiCx.Domain;

// PropX Property Management ↔ CX Portal (spec PropX-Maintenance-CX-Integration-Backend-Spec.md, 29 Nov).
// The portal only reads PropX: events in, surveys out by the portal's own channels, KPIs computed here. Nothing is written to PropX.

/// <summary>One event as PropX sent it. The raw payload is stored first; processing fills ProcessedAt or Error.</summary>
public sealed record PropxEvent(
    string EventId, string EventType, DateTimeOffset OccurredAt, DateTimeOffset ReceivedAt, EnvId EnvId, JsonElement Payload,
    DateTimeOffset? ProcessedAt = null, string? Error = null);

/// <summary>Who a request was waiting on in a stage (spec 7.2): PropX clocks never pause, so the portal splits the time.</summary>
public sealed record PropxStage(string Stage, DateTimeOffset From, string WaitingOn);

public sealed record PropxSignoff(int Round, string Result, DateTimeOffset? AnsweredAt, string? Note);

/// <summary>A maintenance request as the latest event described it, with the stage history the events showed.</summary>
public sealed record PropxRequest
{
    public required string Ref { get; init; }
    public required EnvId EnvId { get; init; }
    public string? UnitId { get; init; }
    public string? PropertyId { get; init; }
    public string? PropertyName { get; init; }
    public string? Category { get; init; }
    public string? Priority { get; init; }
    public DateTimeOffset? LoggedAt { get; init; }
    public DateTimeOffset? FirstResponseAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public DateTimeOffset? CancelledAt { get; init; }
    public DateTimeOffset? RespondBy { get; init; }
    public DateTimeOffset? CompleteBy { get; init; }
    /// <summary>"met" or "breached", exactly as PropX computed it (calendar time, no pause).</summary>
    public string? SlaRespond { get; init; }
    public string? SlaComplete { get; init; }
    public bool Escalated { get; init; }
    public int ReworkCount { get; init; }
    public int NotDoneYetCount { get; init; }
    public string? VendorId { get; init; }
    public string? VendorName { get; init; }
    public string? PropertyManagerId { get; init; }
    public string? CheckerId { get; init; }
    public string? OwnerDecision { get; init; }
    public IReadOnlyList<PropxStage> Stages { get; init; } = [];
    public IReadOnlyList<PropxSignoff> Signoffs { get; init; } = [];
    public required DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>Other PropX records, kept as PropX sent them: kind = inspection, deposit, amc_visit.</summary>
public sealed record PropxRecord(string Kind, string Id, EnvId EnvId, JsonElement Data, DateTimeOffset UpdatedAt);

public enum PropxSurveyStatus { Planned, Sent, Answered, Skipped, Cancelled }

/// <summary>What a survey answer is sliced by (spec 9.7).</summary>
public sealed record PropxContext(
    string? RequestRef, string? TenancyId, string? AgreementNumber, string? VendorId, string? VendorName, string? PropertyManagerId,
    string? CheckerId, string? PropertyId, string? PropertyName, IReadOnlyList<string>? FollowUpStaffIds = null);

/// <summary>Item: csat, ces, nps, vendor_on_time, vendor_quality, vendor_clean, vendor_conduct, informed, came_on_date, report_clear, deductions_explained, text.</summary>
public sealed record PropxAnswer(string Item, double? Score, string? Text);

/// <summary>One survey (S1 to S6b) to one person. A survey with several owners is one per owner.</summary>
public sealed record PropxSurvey
{
    public required string Id { get; init; }
    public required string Code { get; init; }
    public required string TriggerEventId { get; init; }
    public required EnvId EnvId { get; init; }
    public required string ContactId { get; init; }
    public string? Name { get; init; }
    public string? Mobile { get; init; }
    public string? Email { get; init; }
    public string? Language { get; init; }
    /// <summary>tenant or owner.</summary>
    public required string Role { get; init; }
    public required IReadOnlyList<string> Instruments { get; init; }
    /// <summary>When it may go out: the event time plus the survey's delay, moved into 09:00 to 21:00 Gulf time.</summary>
    public required DateTimeOffset DueAt { get; init; }
    public required PropxSurveyStatus Status { get; init; }
    /// <summary>skipped_cap, skipped_suppressed, skipped_dncr, skipped_no_contact.</summary>
    public string? SkipReason { get; init; }
    public ChannelId? Channel { get; init; }
    public DateTimeOffset? SentAt { get; init; }
    public required PropxContext Context { get; init; }
    public IReadOnlyList<PropxAnswer> Answers { get; init; } = [];
    public DateTimeOffset? AnsweredAt { get; init; }
}

/// <summary>A person not to be surveyed (open collection or legal case, Eviction or Violation notice) until it is closed.</summary>
public sealed record PropxSuppression(string ContactId, string Reason, string? CaseRef, EnvId EnvId, DateTimeOffset From, DateTimeOffset? To);

/// <summary>Every send, skip and the reason (spec 5.10).</summary>
public sealed record PropxSendLog(string Id, string SurveyId, string Code, string ContactId, string Outcome, DateTimeOffset At, ChannelId? Channel);
