using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ProofCMS.Core;

namespace ProofCMS.Services.Learning;

/// <param name="Values">The reader's picks: q1, q2, … each the index of the option they chose, counting from 0.</param>
public sealed record CheckQuizInput(string Site, string ItemId, IReadOnlyDictionary<string, string> Values);

/// <summary>One question, once checked: what the reader picked (null when they skipped it), the right option and why.</summary>
public sealed record QuizMark(int Number, int? Picked, int Answer, bool Correct, string? Explanation);

/// <summary>The marked quiz. <see cref="NotFound"/>: no live quiz at that address.</summary>
public sealed record CheckQuizResult(bool NotFound, int Right, int Total, IReadOnlyList<QuizMark> Marks)
{
    public string Message => NotFound ? "That quiz isn't live." : $"You got {Right} of {Total} right.";
}

/// <summary>
/// A reader checks a published quiz (POST /quiz/{site}/{item}; no sign-in). The right answers and explanations stay on the server
/// until then, so the page's source doesn't give them away. Answers are marked against the live version only, and nothing is stored.
/// Any live page whose fields have a <c>questions</c> list (the learning package's Quiz) can be checked.
/// </summary>
public sealed class CheckQuiz(CmsContext ctx)
{
    public const int MaxQuestions = 50;

    public async Task<CheckQuizResult> ExecuteAsync(CheckQuizInput input, CancellationToken ct = default)
    {
        await using var s = await ctx.Store.OpenAsync(ct);
        var site = await s.Sites.GetByKeyAsync(input.Site, ct);
        if (site is null) return Missing;
        var item = await s.Items.GetAsync(input.ItemId, ct);
        if (item is null || item.SiteId != site.Id || item.Kind != ItemKind.Page || item.ArchivedAt is not null || item.LiveVersionId is null) return Missing;
        var version = await s.Versions.GetAsync(item.LiveVersionId, ct);
        if (version is null) return Missing;
        return Mark(Json.ParseObject(version.Fields), input.Values) ?? Missing;
    }

    private static readonly CheckQuizResult Missing = new(true, 0, 0, []);

    /// <summary>Marks the picks against a quiz's fields, or null when the fields hold no questions.</summary>
    public static CheckQuizResult? Mark(JsonObject fields, IReadOnlyDictionary<string, string> values)
    {
        if (fields["questions"] is not JsonArray questions || questions.Count == 0) return null;
        var marks = new List<QuizMark>();
        foreach (var (node, i) in questions.Take(MaxQuestions).Select((q, i) => (q, i)))
        {
            if (node is not JsonObject q || q["options"] is not JsonArray options || q["correct_index"] is not JsonValue c
                || !c.TryGetValue(out int answer) || answer < 0 || answer >= options.Count) continue;
            var n = i + 1;
            int? picked = values.TryGetValue($"q{n}", out var raw) && int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var p)
                          && p >= 0 && p < options.Count ? p : null;
            var why = q["explanation"]?.GetValueKind() == JsonValueKind.String ? q["explanation"]!.GetValue<string>() : null;
            marks.Add(new QuizMark(n, picked, answer, picked == answer, string.IsNullOrWhiteSpace(why) ? null : why));
        }
        return marks.Count == 0 ? null : new CheckQuizResult(false, marks.Count(m => m.Correct), marks.Count, marks);
    }
}
