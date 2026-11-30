using PsiCx.Domain;
using PsiCx.Rules.Access;

namespace PsiCx.Application;

/// <summary>Storage of the audit log. There is no update, no delete and no clear: a real log is never edited.</summary>
public interface IAuditStore
{
    Task AppendAsync(AuditEntry entry, CancellationToken ct = default);
    /// <summary>The newest entry of one person, for the double-event check.</summary>
    Task<AuditEntry?> LastByUserAsync(string userId, CancellationToken ct = default);
    Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken ct = default);
}

public sealed class AuditService(IAuditStore store, IClock clock)
{
    /// <summary>The same person, event and page within two seconds is one event (a double click, a re-render): same rule as the prototype, per person.</summary>
    public static readonly TimeSpan DuplicateWindow = TimeSpan.FromSeconds(2);

    public const int MaxTake = 500;

    /// <summary>Appends one entry. Returns false when it was skipped as a duplicate.</summary>
    public async Task<bool> RecordAsync(Actor actor, AuditKind kind, Bi detail, string path, CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var last = await store.LastByUserAsync(actor.UserId, ct);
        if (last is not null && last.Kind == kind && last.Path == path && last.Detail.En == detail.En && now - last.At < DuplicateWindow)
            return false;
        await store.AppendAsync(new AuditEntry(Guid.NewGuid().ToString("N"), now, actor.UserId, actor.Email, actor.Role, kind, detail, path), ct);
        return true;
    }

    /// <summary>
    /// An entry written by an integration, not by a person (29 Nov, PropX): the user id is "system:&lt;source&gt;", the email the source's
    /// name, and the role Custom because no portal role applies [Proposed]. Never skipped as a duplicate (each event is its own entry).
    /// </summary>
    public Task RecordSystemAsync(string source, AuditKind kind, Bi detail, string path, CancellationToken ct = default)
        => store.AppendAsync(new AuditEntry(Guid.NewGuid().ToString("N"), clock.UtcNow, $"system:{source.ToLowerInvariant()}", $"{source} integration", RoleId.Custom, kind, detail, path), ct);

    /// <summary>The super admin's audit log page: only a role that may open /admin/audit reads it.</summary>
    public async Task<ServiceResult<AuditPage>> QueryAsync(Actor? actor, AuditQuery query, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<AuditPage>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (!PageAccess.CanOpenPage(actor.Role, PageAccess.AuditPage)) return ServiceResult<AuditPage>.Fail(Failure.Forbidden, "The audit log is not open to this role.");
        var q = query with { Skip = Math.Max(0, query.Skip), Take = Math.Clamp(query.Take, 1, MaxTake) };
        return ServiceResult<AuditPage>.Ok(await store.QueryAsync(q, ct));
    }
}

/// <summary>
/// 30 Nov: every export the browser builds (a CSV of a page) is asked for here first. Exporting is a privilege given per person (owner,
/// 26 Nov), so the server checks the person holds it, now, in the directory (not what the browser remembers) and writes the export to the
/// audit log; the browser builds the file only after this answer. A refusal is not logged as an export.
/// </summary>
public sealed class ExportGate(IUserStore users, AuditService audit)
{
    public async Task<ServiceResult<bool>> RecordAsync(Actor? actor, Bi? detail, string? path, CancellationToken ct = default)
    {
        if (actor is null) return ServiceResult<bool>.Fail(Failure.Unauthenticated, "Sign in first.");
        if (string.IsNullOrWhiteSpace(path) || path.Length > 300 || detail is null || string.IsNullOrWhiteSpace(detail.En))
            return ServiceResult<bool>.Fail(Failure.Invalid, "Say what is exported and from which page.");
        var me = await users.GetAsync(actor.UserId, ct);
        if (me is null || me.Status != UserStatus.Active || !me.CanExport)
            return ServiceResult<bool>.Fail(Failure.Forbidden, "Exporting needs the export permission. Ask the Super admin or an Admin.");
        await audit.RecordAsync(actor, AuditKind.DataExported, detail, path, ct);
        return ServiceResult<bool>.Ok(true);
    }
}
