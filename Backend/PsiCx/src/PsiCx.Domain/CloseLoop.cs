namespace PsiCx.Domain;

/// <summary>What a person did after the incident, read from the timeline (Rules and Definitions, Decision 3).</summary>
public sealed record RecoveryEvent(DateTimeOffset At, string Kind, string? Instrument = null, int? Score = null, bool? Complaint = null);

/// <summary>
/// One row of the close-the-loop call list (29 Nov: moved from the collection to the server). Same JSON as DetractorCallItem in
/// React-Frontend/src/types/domain.ts. Dates of the call plan are YYYY-MM-DD strings, as the screens keep them.
/// </summary>
public sealed record CloseLoopItem(
    string Id, string PersonId, ProductId Product, string Environment, EnvId EnvId, Severity Severity, int FirstScore, CallChannel Channel,
    int Attempts, CallStatus Status,
    string? Outcome = null, string? ReasonCode = null, string? Notes = null, string? ResurveyOn = null, int? SecondScore = null,
    DateTimeOffset? ResurveyedAt = null, DateTimeOffset? RecoveredAt = null, string? Instrument = null, DateTimeOffset? IncidentAt = null,
    IReadOnlyList<RecoveryEvent>? FollowUps = null, string? NextAttemptOn = null, string? DueOn = null, int Rev = 0);
