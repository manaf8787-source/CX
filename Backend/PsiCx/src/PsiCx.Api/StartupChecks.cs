namespace PsiCx.Api;

/// <summary>
/// 30 Nov: what must be set before the API runs anywhere but a developer's machine. Every secret comes from the server's configuration
/// (environment variables, user-secrets, or the vault), never from appsettings.json in the repository. Outside Development a missing
/// required value stops the start with the full list, so nothing runs half set up; a missing optional connection is a warning (that
/// connection refuses its calls until it is set).
/// </summary>
public static class StartupChecks
{
    public sealed record Report(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings);

    public static Report Check(IConfiguration c, bool isDevelopment)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        if (isDevelopment) return new Report(errors, warnings);

        var sessionKey = c["Auth:SessionKey"];
        if (string.IsNullOrWhiteSpace(sessionKey)) errors.Add("Auth:SessionKey is not set (the secret that signs sign-in tokens, 32+ characters).");
        else if (sessionKey.Length < 32) errors.Add("Auth:SessionKey is shorter than 32 characters.");

        if (string.IsNullOrWhiteSpace(c.GetConnectionString("PsiCx")) && !c.GetValue("Storage:AllowInMemory", false))
            errors.Add("ConnectionStrings:PsiCx is not set: the data would be kept in memory and lost at every restart. Set it, or Storage:AllowInMemory=true for a throwaway demo.");

        var hrSecret = c["Integrations:HrSurveys:Secret"];
        if (string.IsNullOrWhiteSpace(hrSecret)) errors.Add("Integrations:HrSurveys:Secret is not set (signs the employee survey links, 32+ characters).");
        else if (hrSecret.Length < 32) errors.Add("Integrations:HrSurveys:Secret is shorter than 32 characters.");

        var linkBase = c["Integrations:HrSurveys:LinkBase"];
        if (string.IsNullOrWhiteSpace(linkBase) || !Uri.TryCreate(linkBase, UriKind.Absolute, out var link) || link.Scheme != Uri.UriSchemeHttps || link.Host.EndsWith(".example", StringComparison.OrdinalIgnoreCase))
            errors.Add("Integrations:HrSurveys:LinkBase is not the portal's https address for survey links (for example https://cx.psi-group.ae/s/).");

        var origins = c.GetSection("Cors:Origins").Get<string[]>() ?? [];
        if (origins.Length == 0) warnings.Add("Cors:Origins is empty: no browser address may call the API (set the portal's https address).");
        foreach (var o in origins)
            if (!Uri.TryCreate(o, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || u.IsLoopback)
                errors.Add($"Cors:Origins has '{o}': outside Development only the portal's https address is allowed.");

        if (string.IsNullOrWhiteSpace(c["Integrations:PropX:Secret"])) warnings.Add("Integrations:PropX:Secret is not set: PropX events are refused until it is.");
        if (!c.GetSection("Integrations:ProductApps").GetChildren().Any()) warnings.Add("Integrations:ProductApps has no key: the product apps cannot ask for survey questions yet.");
        return new Report(errors, warnings);
    }
}
