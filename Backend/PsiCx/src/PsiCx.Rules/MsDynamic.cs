using System.Text.Json;
using PsiCx.Domain;

namespace PsiCx.Rules;

public sealed record MsScoreResult(int? Score, bool CriticalFailure, IReadOnlyList<string> CriticalQuestionIds);

/// <summary>Port of src/utils/msDynamic.ts: visibility, score and validation of a built checklist. Answers are JSON: an option id, a list of option ids, "yes"/"no", 1 to 5, text, or a list of file ids.</summary>
public static class MsDynamic
{
    public const int MaxFilesPerQuestion = 10;
    public const int FloorPct = 60;

    public static bool HasOptions(MsQuestionType t) => t is MsQuestionType.Single or MsQuestionType.Multi or MsQuestionType.Dropdown;
    public static bool Scorable(MsQuestionType t) => t is not (MsQuestionType.Text or MsQuestionType.File);

    private static IReadOnlyList<string> Ids(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() is { Length: > 0 } s ? [s] : [],
        JsonValueKind.Array => v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList(),
        _ => [],
    };

    private static bool Answered(MsQuestion q, JsonElement? v)
    {
        if (v is not { } a) return false;
        return q.Type switch
        {
            MsQuestionType.Rating => a.ValueKind == JsonValueKind.Number,
            MsQuestionType.Text => a.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(a.GetString()),
            MsQuestionType.Multi or MsQuestionType.File => Ids(a).Count > 0,
            _ => a.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(a.GetString()),
        };
    }

    /// <summary>Shown when there is no condition, or when the parent is shown and its answer is one of the chosen answers. A checklist parent counts when any ticked answer is chosen. [Proposed]</summary>
    public static bool IsVisible(MsQuestion q, IReadOnlyList<MsQuestion> all, IReadOnlyDictionary<string, JsonElement> answers) => IsVisible(q, all, answers, 0);

    private static bool IsVisible(MsQuestion q, IReadOnlyList<MsQuestion> all, IReadOnlyDictionary<string, JsonElement> answers, int depth)
    {
        if (q.ShowIf is not { } s) return true;
        if (depth > all.Count) return false; // a loop is never shown
        var parent = all.FirstOrDefault(p => p.Id == s.QuestionId);
        if (parent is null || !IsVisible(parent, all, answers, depth + 1)) return false;
        if (!answers.TryGetValue(parent.Id, out var v)) return false;
        return Ids(v).Any(s.OptionIds.Contains);
    }

    public static IReadOnlyList<MsQuestion> Visible(IReadOnlyList<MsQuestion> all, IReadOnlyDictionary<string, JsonElement> answers) =>
        all.Where(q => IsVisible(q, all, answers)).ToList();

    /// <summary>The answers that still count: hidden questions are dropped, as the stored answers are after a change hides them.</summary>
    public static IReadOnlyDictionary<string, JsonElement> Effective(IReadOnlyList<MsQuestion> all, IReadOnlyDictionary<string, JsonElement> answers)
    {
        var vis = Visible(all, answers).Select(q => q.Id).ToHashSet();
        return answers.Where(a => vis.Contains(a.Key)).ToDictionary(a => a.Key, a => a.Value);
    }

    /// <summary>Required visible questions with no answer.</summary>
    public static IReadOnlyList<string> Missing(IReadOnlyList<MsQuestion> all, IReadOnlyDictionary<string, JsonElement> answers) =>
        Visible(all, answers).Where(q => q.Required && !Answered(q, answers.TryGetValue(q.Id, out var v) ? v : null)).Select(q => q.Id).ToList();

    private static double? Share(MsQuestion q, JsonElement v)
    {
        switch (q.Type)
        {
            case MsQuestionType.Yesno: return v.ValueKind == JsonValueKind.String ? v.GetString() switch { "yes" => 1, "no" => 0, _ => null } : null;
            case MsQuestionType.Rating:
                if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out var n)) return null;
                return (Math.Clamp(n, 1, 5) - 1) / 4;
            case MsQuestionType.Single or MsQuestionType.Dropdown:
                return q.Options?.FirstOrDefault(o => v.ValueKind == JsonValueKind.String && o.Id == v.GetString()) is { } o1 ? o1.Score / 100.0 : null;
            case MsQuestionType.Multi:
                var ticked = Ids(v);
                var sum = q.Options?.Where(o => ticked.Contains(o.Id)).Sum(o => o.Score) ?? 0;
                return ticked.Count == 0 ? null : Math.Min(100, sum) / 100.0;
            default: return null;
        }
    }

    private static bool IsCriticalFailure(MsQuestion q, JsonElement v) => q.Type switch
    {
        MsQuestionType.Yesno => v.ValueKind == JsonValueKind.String && v.GetString() == "no",
        MsQuestionType.Rating => v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && n <= 2,
        MsQuestionType.Single or MsQuestionType.Dropdown or MsQuestionType.Multi => (q.Options ?? []).Any(o => o.Fails && Ids(v).Contains(o.Id)),
        _ => false,
    };

    /// <summary>Score = round(100 × Σ(weight × share) ÷ Σ(weight of the answered, visible, weighted questions)); no such answer, no score. Hidden questions never count.</summary>
    public static MsScoreResult Score(IReadOnlyList<MsQuestion> all, IReadOnlyDictionary<string, JsonElement> answers)
    {
        double top = 0, bottom = 0;
        var crit = new List<string>();
        foreach (var q in Visible(all, answers))
        {
            if (!Scorable(q.Type) || !answers.TryGetValue(q.Id, out var v) || !Answered(q, v)) continue;
            if (q.Critical && IsCriticalFailure(q, v)) crit.Add(q.Id);
            if (q.Weight <= 0 || Share(q, v) is not { } share) continue;
            top += q.Weight * share;
            bottom += q.Weight;
        }
        int? score = bottom > 0 ? (int)Math.Round(100 * top / bottom, MidpointRounding.AwayFromZero) : null;
        return new MsScoreResult(score, crit.Count > 0, crit);
    }

    /// <summary>
    /// 30 Nov: one line of the visit evidence on a case. Null when the question is not scored, hidden or not answered. A scored answer
    /// passes when it is not a failing answer and earns at least half the question's points [Proposed].
    /// </summary>
    public static bool? Passed(MsQuestion q, IReadOnlyDictionary<string, JsonElement> answers)
    {
        if (q.Id is null || !Scorable(q.Type) || !answers.TryGetValue(q.Id, out var v) || !Answered(q, v)) return null;
        if (IsCriticalFailure(q, v)) return false;
        return Share(q, v) is not { } share || share >= 0.5;
    }

    /// <summary>The existing shopper rule: a critical failure is critical, a visit under the floor is at least medium, the rest is low.</summary>
    public static string Severity(int? score, bool critical, int floorPct = FloorPct) =>
        critical ? "critical" : score is { } s && s < floorPct ? "medium" : "low";

    /// <summary>The problems that stop a send-for-approval or a publish. Empty means valid. A draft is saved without this check.</summary>
    public static IReadOnlyList<string> Validate(string? nameEn, string? nameAr, IReadOnlyList<MsQuestion> questions)
    {
        var p = new List<string>();
        if (string.IsNullOrWhiteSpace(nameEn) && string.IsNullOrWhiteSpace(nameAr)) p.Add("The checklist needs a name.");
        if (questions.Count == 0) { p.Add("Add at least one question."); return p; }
        var ordered = questions.OrderBy(q => q.Position).ToList();
        if (ordered.Select(q => q.Id).Distinct().Count() != ordered.Count) p.Add("Question ids must be unique.");
        var weight = ordered.Where(q => Scorable(q.Type)).Sum(q => q.Weight);
        if (weight != 100) p.Add($"The weights of the scored questions add up to {weight}; they must add up to 100.");
        for (var i = 0; i < ordered.Count; i++)
        {
            var q = ordered[i];
            var n = i + 1;
            if (string.IsNullOrWhiteSpace(q.TextEn) && string.IsNullOrWhiteSpace(q.TextAr)) p.Add($"Question {n} needs its text.");
            if (q.Weight is < 0 or > 100) p.Add($"Question {n}: the weight is 0 to 100.");
            if (q.Critical && !Scorable(q.Type)) p.Add($"Question {n}: a text or file question cannot be critical.");
            if (HasOptions(q.Type))
            {
                var opts = q.Options ?? [];
                if (opts.Count < 2) p.Add($"Question {n} needs at least 2 answers.");
                if (opts.Any(o => string.IsNullOrWhiteSpace(o.LabelEn) && string.IsNullOrWhiteSpace(o.LabelAr))) p.Add($"Question {n}: every answer needs a label.");
                if (opts.Any(o => o.Score is < 0 or > 100)) p.Add($"Question {n}: answer scores are 0 to 100.");
                if (opts.Select(o => o.Id).Distinct().Count() != opts.Count) p.Add($"Question {n}: answer ids must be unique.");
            }
            else if (q.Options is { Count: > 0 }) p.Add($"Question {n}: only choice questions have answers.");
            if (q.Type == MsQuestionType.File)
            {
                if (q.Accept is not { Count: > 0 }) p.Add($"Question {n}: choose what the shopper may attach.");
            }
            else if (q.Accept is { Count: > 0 }) p.Add($"Question {n}: only file questions accept attachments.");
            if (q.ShowIf is { } s)
            {
                var pi = ordered.FindIndex(x => x.Id == s.QuestionId);
                if (pi < 0 || pi >= i) p.Add($"Question {n}: a condition must depend on an earlier question.");
                else
                {
                    var parent = ordered[pi];
                    var valid = parent.Type == MsQuestionType.Yesno ? new[] { "yes", "no" } : HasOptions(parent.Type) ? (parent.Options ?? []).Select(o => o.Id).ToArray() : null;
                    if (valid is null) p.Add($"Question {n}: a condition can depend on a yes/no or a choice question only.");
                    else if (s.OptionIds.Count == 0) p.Add($"Question {n}: choose at least one answer for the condition.");
                    else if (s.OptionIds.Any(o => !valid.Contains(o))) p.Add($"Question {n}: the condition names an answer the question does not have.");
                }
            }
        }
        return p;
    }

    /// <summary>Whether the answer has the right shape for its question; the problem text, or null.</summary>
    public static string? CheckValue(MsQuestion q, JsonElement v)
    {
        switch (q.Type)
        {
            case MsQuestionType.Yesno: return v.ValueKind == JsonValueKind.String && v.GetString() is "yes" or "no" ? null : "Answer yes or no.";
            case MsQuestionType.Rating: return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n is >= 1 and <= 5 ? null : "A rating is 1 to 5.";
            case MsQuestionType.Text: return v.ValueKind == JsonValueKind.String && v.GetString()!.Length <= 4000 ? null : "Text is up to 4000 characters.";
            case MsQuestionType.Single or MsQuestionType.Dropdown:
                return v.ValueKind == JsonValueKind.String && (q.Options ?? []).Any(o => o.Id == v.GetString()) ? null : "Choose one of the answers.";
            case MsQuestionType.Multi:
                var ids = v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : null).ToList() : null;
                return ids is not null && ids.All(i => i is not null && (q.Options ?? []).Any(o => o.Id == i)) && ids.Distinct().Count() == ids.Count ? null : "Choose from the answers listed.";
            default:
                var files = v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : null).ToList() : null;
                return files is not null && files.All(f => !string.IsNullOrWhiteSpace(f)) && files.Count <= MaxFilesPerQuestion ? null : $"Attach up to {MaxFilesPerQuestion} files.";
        }
    }

    /// <summary>The Mystery shopper page check: the CX manager always; a shopper (own tasks only); everyone else the person's own switch, which defaults on for the CX team only.</summary>
    public static bool HasAccess(RoleId role, bool? msAccess, bool disabled = false) =>
        !disabled && (role is RoleId.Cxmgr or RoleId.Shopper || (msAccess ?? role == RoleId.Cxteam));

    /// <summary>WhatsApp Flows cannot take audio, so a checklist that allows audio is not offered the in-chat mode.</summary>
    public static bool FlowCompatible(IReadOnlyList<MsQuestion> questions) =>
        !questions.Any(q => q.Type == MsQuestionType.File && (q.Accept ?? []).Contains(MsAccept.Audio));
}
