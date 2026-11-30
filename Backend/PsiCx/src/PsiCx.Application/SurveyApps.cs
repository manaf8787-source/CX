using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PsiCx.Domain;
using PsiCx.Rules;

namespace PsiCx.Application;

/// <summary>One measure of an in-app answer: nps (0–10), csat (1–5) or ces (1–5 or 1–7).</summary>
public sealed record AppMeasure(Measure Measure, int Score, int? Scale = null, string? Comment = null);

/// <summary>An answer given inside a product's app (spec part A, sections 4 and 8). Idempotent on AnswerId; late uploads are accepted.</summary>
public sealed record AppAnswer(string AnswerId, string ContactId, ProductId Product, EnvId EnvId, string Moment, string EventId, DateTimeOffset AnsweredAt, IReadOnlyList<AppMeasure> Measures);

public sealed record AppAnswerResult(bool Duplicate, int Recorded);
public sealed record SurveyDefinition(string Product, string Moment, string ETag, IReadOnlyList<JsonElement> Sets);

/// <summary>
/// For the product apps (Club, Wallet, Tour Estate, the PSI Real Estate app): the questions to show for a moment, cacheable by ETag, and the
/// answers posted back. The apps sign in with a product key (config Integrations:ProductApps:{product}:Key) [Proposed: a real service
/// account later]. An answer is also an in-app invitation in the person's history (exempt from the caps when the policy says so).
/// </summary>
public sealed class SurveyAppService(ISettingsStore settings, SurveyService surveys, ISurveyContactStore contacts, IContactGate gate, IClock clock)
{
    private static readonly HashSet<string> NpsMoments = ["nps_milestone", ContactPolicyRules.BrandNps];

    /// <summary>
    /// The survey sets of the product for this moment: a set that names the moment (field "moment"), otherwise by instrument (the NPS set for
    /// an NPS moment, the transaction and effort sets otherwise). [Proposed]
    /// </summary>
    public async Task<ServiceResult<SurveyDefinition>> DefinitionAsync(string product, string moment, CancellationToken ct = default)
    {
        if (!Enum.TryParse<ProductId>(product, true, out _)) return ServiceResult<SurveyDefinition>.Fail(Failure.NotFound, "No such product.");
        if (ContactPolicyRules.Moments.All(m => m.Id != moment)) return ServiceResult<SurveyDefinition>.Fail(Failure.NotFound, "No such moment.");
        var v = await settings.CurrentAsync(SettingKeys.SurveySets, ct);
        var sets = v?.Value is { ValueKind: JsonValueKind.Array } arr ? arr.EnumerateArray().Where(x => Str(x, "product")?.Equals(product, StringComparison.OrdinalIgnoreCase) == true).ToList() : [];
        var named = sets.Where(x => Str(x, "moment") == moment).ToList();
        var pick = named.Count > 0 ? named : sets.Where(x => NpsMoments.Contains(moment) ? Str(x, "id") == "nps" : Str(x, "id") is "tx" or "ces").ToList();
        var tag = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{v?.Version ?? 0}|{product}|{moment}|{string.Join(",", pick.Select(p => p.GetRawText()))}")))[..16].ToLowerInvariant();
        return ServiceResult<SurveyDefinition>.Ok(new SurveyDefinition(product.ToLowerInvariant(), moment, tag, pick.Select(p => p.Clone()).ToList()));
    }

    public async Task<ServiceResult<AppAnswerResult>> AnswerAsync(AppAnswer a, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(a.AnswerId) || a.AnswerId.Length > 100) return ServiceResult<AppAnswerResult>.Fail(Failure.Invalid, "An answer needs its id.");
        if (string.IsNullOrWhiteSpace(a.ContactId)) return ServiceResult<AppAnswerResult>.Fail(Failure.Invalid, "An unidentified customer is never surveyed.");
        if (ContactPolicyRules.Moments.All(m => m.Id != a.Moment)) return ServiceResult<AppAnswerResult>.Fail(Failure.Invalid, "No such moment.");
        if (a.Measures is null || a.Measures.Count == 0) return ServiceResult<AppAnswerResult>.Fail(Failure.Invalid, "An answer has at least one score.");
        if (a.AnsweredAt > clock.UtcNow.AddMinutes(5)) return ServiceResult<AppAnswerResult>.Fail(Failure.Invalid, "An answer cannot be in the future.");
        var raw = JsonSerializer.SerializeToElement(a, PsiJson.Create());
        if (!await contacts.TryAddAppAnswerAsync(a.AnswerId, raw, ct)) return ServiceResult<AppAnswerResult>.Ok(new AppAnswerResult(true, 0));
        var recorded = 0;
        var moment = ContactPolicyRules.Moments.First(m => m.Id == a.Moment);
        foreach (var m in a.Measures)
        {
            var r = await surveys.RecordFromAppAsync(new RecordResponse(a.ContactId, a.Product, a.EnvId, m.Measure, m.Score, m.Scale, ChannelId.App, a.AnsweredAt, null,
                Comment: m.Comment, Digital: true, Moment: new Bi(moment.En, moment.Ar)), ct);
            if (r.IsOk) recorded++;
        }
        var instrument = a.Measures.Any(m => m.Measure == Measure.Nps) ? ContactPolicyRules.Nps : ContactPolicyRules.CsatCes;
        // 30 Nov: a survey the portal asked the app to show (POST products/{p}/events) was counted then; the answer does not count it twice
        var counted = (await contacts.InvitationsAsync(a.ContactId, ct)).Any(i => i.EventId == a.EventId && i.Moment == a.Moment && i.Product == a.Product.ToString().ToLowerInvariant());
        if (!counted) await gate.RecordSentAsync(new SurveyCandidate(a.ContactId, a.Product.ToString().ToLowerInvariant(), instrument, a.Moment, a.EventId, a.AnsweredAt, "in_app"), "app", ct);
        return ServiceResult<AppAnswerResult>.Ok(new AppAnswerResult(false, recorded));
    }

    private static string? Str(JsonElement o, string n) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
