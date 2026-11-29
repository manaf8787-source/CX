namespace PsiCx.Application;

/// <summary>Gone (29 Nov): the thing exists but is over, e.g. a closed employee survey (HTTP 410).</summary>
public enum Failure { Unauthenticated, Forbidden, NotFound, Conflict, Invalid, Gone }

/// <summary>What a service returns: a value, or a reason it refused. The API maps the reason to an HTTP status.</summary>
public sealed class ServiceResult<T>
{
    public T? Value { get; }
    public Failure? Error { get; }
    public string? Message { get; }
    /// <summary>The list of problems behind a refusal (for example every validation problem of a checklist).</summary>
    public IReadOnlyList<string>? Details { get; }
    public bool IsOk => Error is null;

    private ServiceResult(T? value, Failure? error, string? message, IReadOnlyList<string>? details = null) { Value = value; Error = error; Message = message; Details = details; }

    public static ServiceResult<T> Ok(T value) => new(value, null, null);
    public static ServiceResult<T> Fail(Failure error, string message) => new(default, error, message);
    public static ServiceResult<T> Fail(Failure error, string message, IReadOnlyList<string> details) => new(default, error, message, details);
}
