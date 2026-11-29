namespace PsiCx.Domain;

/// <summary>In-app notification kinds (29 Nov): a new item in My inbox, an item past its date, an escalation to the CX manager, the 07:00 daily brief.</summary>
public enum NotificationKind { InboxNew, Overdue, Escalation, DailyBrief }

/// <summary>One notification for one person. Key makes it unique per person (the same inbox row is never notified twice).</summary>
public sealed record Notification(string Id, string UserId, NotificationKind Kind, Bi Text, string Target, string Key, DateTimeOffset CreatedAt, DateTimeOffset? ReadAt = null);
