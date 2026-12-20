using System.Text.Json.Nodes;
using ProofCMS.Core;

namespace ProofCMS.Workflow;

/// <summary>
/// The two ways one ProofCMS site can run. Both are the same code; the edition only changes how a submitted change goes live.
/// Switching edition changes no content, history or proof record.
/// </summary>
public enum Edition
{
    /// <summary>For creators and educators: a change publishes when it is submitted, and AI review is advice scored 0 to 10.</summary>
    Lite,
    /// <summary>For teams that must show who agreed: workflow rules, approvals with a passkey and AI review that can hold a change.</summary>
    Proof,
}

/// <summary>Reads and describes a site's edition, kept in <c>site.settings.edition</c> as <c>"lite"</c> or <c>"proof"</c>.</summary>
public static class Editions
{
    /// <summary>A site that never chose keeps today's behaviour: Proof.</summary>
    public const Edition Default = Edition.Proof;

    public static Edition Of(string? siteSettingsJson)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(siteSettingsJson)) return Default;
            return Of(JsonNode.Parse(siteSettingsJson) as JsonObject);
        }
        catch (System.Text.Json.JsonException) { return Default; }
    }

    public static Edition Of(JsonObject? settings) =>
        TryParse(settings?["edition"]?.ToString(), out var e) ? e : Default;

    public static bool TryParse(string? value, out Edition edition)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "lite": edition = Edition.Lite; return true;
            case "proof": edition = Edition.Proof; return true;
            default: edition = Default; return false;
        }
    }

    public static string Name(Edition e) => e == Edition.Lite ? "lite" : "proof";

    public static string Describe(Edition e) => e == Edition.Lite
        ? "Lite: a change publishes when it is submitted, and AI review is advice scored 0 to 10"
        : "Proof: workflow rules decide what publishes on its own and what waits for 1 to 3 people, and AI review can hold a change for a person";

    /// <summary>
    /// The advice score shown on Lite: the average of the AI scores that ran, on a 0 to 10 scale, or null when none ran.
    /// Scores are 0 to 100 inside ProofCMS, so the review record keeps the full detail.
    /// </summary>
    public static int? AdviceScore(IEnumerable<DimensionResult> dims)
    {
        var scores = dims.Where(d => d.Error is null && !d.Skipped && d.Score is not null).Select(d => d.Score!.Value).ToList();
        if (scores.Count == 0) return null;
        return (int)Math.Round(scores.Average() / 10.0, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// The Lite decision. AI review is advice, so a low score or a failed AI check never holds the change. Two code checks still
    /// return a draft to its author, because publishing would break what the author said in the brief: an embargo that hasn't
    /// passed, and content the brief says has expired.
    /// </summary>
    public static ReviewDecision DecideLite(IReadOnlyList<DimensionResult> dims, IEnumerable<ReviewCheck>? rules = null)
    {
        var blocking = dims.SelectMany(d => d.Checks).Concat(rules ?? [])
            .Where(c => !c.Passed && c.Deterministic && c.Name is "Embargo" or "Expiry").DistinctBy(c => c.Name).ToList();
        if (blocking.Count > 0)
            return new(ReviewOutcome.Returned, WorkflowAction.ReturnByAgent, string.Join("; ", blocking.Select(c => c.Evidence)), false);
        var score = AdviceScore(dims);
        var advice = dims.Where(d => d.Error is null && !d.Skipped && !d.Passed).Select(d => d.Dimension.ToString()).ToList();
        var reason = "Lite edition: published when submitted; AI review is advice"
            + (score is int s ? $" and scored it {s}/10" : ", and no AI score was available")
            + (advice.Count > 0 ? $" (suggestions on {string.Join(", ", advice)})" : "");
        return new(ReviewOutcome.AutoApproved, WorkflowAction.AutoApprove, reason, false);
    }
}
