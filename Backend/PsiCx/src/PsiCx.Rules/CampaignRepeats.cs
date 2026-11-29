using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PsiCx.Domain;

namespace PsiCx.Rules;

/// <summary>Campaign types and links (26 Nov). The CX manager's links win; a code in the campaign name links it on first sight; anything else arrives as a marketing campaign, not linked.</summary>
public static partial class CampaignLinks
{
    [GeneratedRegex(@"MKT-\d{4}-\d{3}")]
    private static partial Regex MarketingCode();

    public static readonly IReadOnlyList<CampaignKind> CustomerKinds = [CampaignKind.Marketing, CampaignKind.CxInterview];

    public static bool IsMarketingCode(string code) => Regex.IsMatch(code, @"^MKT-\d{4}-\d{3}$");

    public static (CampaignLink Link, bool Edited, bool Auto) Of(string campaign, IReadOnlyDictionary<string, CampaignLink>? overrides)
    {
        if (overrides is not null && overrides.TryGetValue(campaign, out var o)) return (o, true, false);
        var m = MarketingCode().Match(campaign);
        return m.Success ? (new CampaignLink(CampaignKind.Marketing, m.Value), false, true) : (new CampaignLink(CampaignKind.Marketing, null), false, false);
    }
}

public sealed record ChannelCounts(
    [property: JsonPropertyName("ai_call")] int AiCall,
    [property: JsonPropertyName("whatsapp")] int Whatsapp,
    [property: JsonPropertyName("sms")] int Sms,
    [property: JsonPropertyName("email")] int Email);

public sealed record CampaignCount(string Campaign, int Attempts);
public sealed record CampaignCustomers(string Campaign, int Customers);

/// <summary>Each customer's attempts inside the filter, with the counts the Repeat contacts tab shows.</summary>
public sealed record RepeatRow(
    string CrmContactId, EnvId EnvId, int Total, int Calls, ChannelCounts ByChannel, IReadOnlyList<CampaignCount> PerCampaign, int MaxInOne, DateTimeOffset Last,
    [property: JsonIgnore] IReadOnlyList<ContactTouch> Touches);

public sealed record RepeatSummary(
    int Customers, int RepeatedInOne, int MultiCampaign, int ThreePlus, int MostTouches, int Attempts, int UnlistedAttempts, IReadOnlyList<CampaignCustomers> ByCampaign);

/// <summary>From and To are Gulf-time days, both included. <c>Campaign</c> is one campaign or null for all; <c>Counted</c> says which campaigns count (the chosen kinds).</summary>
public sealed record RepeatFilter(DateOnly From, DateOnly To, EnvScope Scope, string? Campaign, Func<string, bool> Counted);

public static class ContactRepeats
{
    private static readonly TimeSpan Gulf = TimeSpan.FromHours(4);

    public static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime((at + Gulf).UtcDateTime);

    public static IEnumerable<ContactTouch> Inside(IEnumerable<ContactTouch> touches, RepeatFilter f) =>
        touches.Where(t => DayOf(t.At) >= f.From && DayOf(t.At) <= f.To && f.Scope.Includes(t.EnvId) && f.Counted(t.Campaign) && (f.Campaign is null || t.Campaign == f.Campaign));

    /// <summary>Customers with at least one attempt inside the filter, most attempts first (ties: the latest attempt first).</summary>
    public static IReadOnlyList<RepeatRow> Rows(IEnumerable<ContactTouch> touches, RepeatFilter f)
    {
        var rows = new List<RepeatRow>();
        foreach (var g in Inside(touches, f).Where(t => t.CrmContactId is not null).GroupBy(t => t.CrmContactId!))
        {
            var list = g.OrderBy(t => t.At).ToList();
            int Of(TouchChannel c) => list.Count(t => t.Channel == c);
            var per = list.GroupBy(t => t.Campaign).Select(x => new CampaignCount(x.Key, x.Count())).OrderByDescending(x => x.Attempts).ThenBy(x => x.Campaign, StringComparer.Ordinal).ToList();
            rows.Add(new RepeatRow(g.Key, list[^1].EnvId, list.Count, Of(TouchChannel.AiCall),
                new ChannelCounts(Of(TouchChannel.AiCall), Of(TouchChannel.Whatsapp), Of(TouchChannel.Sms), Of(TouchChannel.Email)), per, per[0].Attempts, list[^1].At, list));
        }
        return rows.OrderByDescending(r => r.Total).ThenByDescending(r => r.Last).ThenBy(r => r.CrmContactId, StringComparer.Ordinal).ToList();
    }

    public static RepeatSummary Summarize(IReadOnlyList<RepeatRow> rows, int unlistedAttempts) => new(
        rows.Count, rows.Count(r => r.MaxInOne >= 2), rows.Count(r => r.PerCampaign.Count >= 2), rows.Count(r => r.PerCampaign.Count >= 3),
        rows.Count == 0 ? 0 : rows.Max(r => r.Total), rows.Sum(r => r.Total) + unlistedAttempts, unlistedAttempts,
        rows.SelectMany(r => r.PerCampaign.Where(c => c.Attempts >= 2).Select(c => c.Campaign)).GroupBy(c => c)
            .Select(g => new CampaignCustomers(g.Key, g.Count())).OrderByDescending(x => x.Customers).ThenBy(x => x.Campaign, StringComparer.Ordinal).ToList());
}
