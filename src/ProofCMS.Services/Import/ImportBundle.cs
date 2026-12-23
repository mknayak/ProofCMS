using System.Text.Json.Serialization;

namespace ProofCMS.Services.Import;

// ------------------------------------------------------------------------------------------------------------------
// What an importer brings in, independent of where it came from: series, posts and quizzes with their old URLs.
// A source reader (the TechWayFit export reader in ProofCMS.Import) fills this; BlogImport writes it as drafts.
// ------------------------------------------------------------------------------------------------------------------

public sealed record ImportBundle(
    IReadOnlyList<ImportSeries> Series,
    IReadOnlyList<ImportPost> Posts,
    IReadOnlyList<ImportQuiz> Quizzes,
    string? Source = null)
{
    /// <summary>Things the reader couldn't bring in, listed in the report.</summary>
    public List<string> ReaderNotes { get; init; } = [];
}

/// <summary>A run of posts. <see cref="Url"/> is its page (a blog index listing the series); null for a plain list such as "Ungrouped".</summary>
public sealed record ImportSeries(
    string Key,
    string Title,
    string Url,
    string? Description,
    string? IntroHtml,
    bool IsSeries = true);

public sealed record ImportPost(
    string SourceId,
    string Url,
    string Title,
    string? Summary,
    string Html,
    string? Author = null,
    string? Category = null,
    IReadOnlyList<string>? Tags = null,
    int? ReadingMinutes = null,
    string? SeriesKey = null,
    /// <summary>The post's place in its series as the source sorted it; the importer numbers posts 1, 2, 3 … from this.</summary>
    double? SortOrder = null,
    string? SeoTitle = null,
    string? SeoDescription = null,
    string? OgImage = null,
    string? CanonicalUrl = null,
    bool NoIndex = false,
    string? FocusKeyword = null,
    string? SourceStatus = null);

public sealed record ImportQuiz(
    string SourceId,
    string Url,
    string Title,
    string? Description,
    string? SeriesKey,
    IReadOnlyList<ImportQuestion> Questions,
    string? SourceStatus = null);

public sealed record ImportQuestion(string Question, IReadOnlyList<string> Options, int CorrectIndex, string? Explanation);

/// <summary>How a run behaves.</summary>
public sealed record ImportOptions
{
    /// <summary>Check everything and report, but write nothing.</summary>
    public bool DryRun { get; init; } = true;
    /// <summary>Where relative image paths (/assets/…) live, e.g. https://techwayfit.com. Images need it, or they are left out.</summary>
    public string? MediaBaseUrl { get; init; }
    /// <summary>Download each image and store it in ProofCMS's media library, so pages stop depending on the old site.</summary>
    public bool CopyMedia { get; init; }
    /// <summary>Fetches an image when <see cref="CopyMedia"/> is on: bytes, or null when it can't be fetched.</summary>
    [JsonIgnore]
    public Func<string, CancellationToken, Task<byte[]?>>? Download { get; init; }
    /// <summary>Title for an index page the importer has to add above a post (e.g. /blogs), when the source has none.</summary>
    public IReadOnlyDictionary<string, string> IndexTitles { get; init; } = new Dictionary<string, string>();
}
