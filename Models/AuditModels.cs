namespace NaughtyCommits.Models;

public sealed record CommitRecord(
    string Id,
    string Sha,
    string Url,
    string Repository,
    string Message,
    DateTimeOffset AuthoredAt,
    IReadOnlyList<string> ParentShas)
{
    public string FirstLine => Message.Split('\n', 2)[0].TrimEnd('\r');
    public bool IsMerge => ParentShas.Count > 1;
}

public enum AuditErrorKind { InvalidUsername, UnknownUser, NoCommits, RateLimited, Offline, Unexpected }

public sealed record AuditError(
    AuditErrorKind Kind,
    string Message,
    DateTimeOffset? RetryAt = null);

public sealed record RandomUserResult(string? Username, AuditError? Error = null)
{
    public bool IsSuccess => !string.IsNullOrWhiteSpace(Username) && Error is null;
}

public enum CommitSource { Search, RepositoryFallback, Demo }

public sealed record CommitFetchResult(
    IReadOnlyList<CommitRecord> Commits,
    CommitSource Source,
    AuditError? Error = null)
{
    public bool IsSuccess => Error is null;
}

public enum NaughtyRank { SuspiciouslyNice, LumpOfCoal, BirchSwitch, InTheSack }

public static class NaughtyRanks
{
    public static NaughtyRank FromScore(int score) => Math.Clamp(score, 0, 100) switch
    {
        < 25 => NaughtyRank.SuspiciouslyNice,
        < 50 => NaughtyRank.LumpOfCoal,
        < 75 => NaughtyRank.BirchSwitch,
        _ => NaughtyRank.InTheSack
    };

    public static string DisplayName(this NaughtyRank rank) => rank switch
    {
        NaughtyRank.SuspiciouslyNice => "Suspiciously Nice",
        NaughtyRank.LumpOfCoal => "Lump of Coal",
        NaughtyRank.BirchSwitch => "Birch Switch",
        NaughtyRank.InTheSack => "In the Sack",
        _ => throw new ArgumentOutOfRangeException(nameof(rank))
    };
}

public sealed record ScoredCommit(
    CommitRecord Commit,
    int NaughtyPoints,
    IReadOnlyList<string> Reasons,
    string Comment);

public sealed record AuditScore(
    int Score,
    NaughtyRank Rank,
    int EvaluatedCommitCount,
    IReadOnlyList<ScoredCommit> WorstCommits)
{
    public IReadOnlyList<ScoredCommit> BestCommits { get; init; } = [];
}

public sealed record RoastCommitComment(string CommitId, string Comment);

public sealed record RoastVerdict(
    string Roast,
    string Penance,
    bool IsFallback,
    IReadOnlyList<RoastCommitComment>? CommitComments = null,
    IReadOnlyList<RoastCommitComment>? BestCommitComments = null);

public sealed record AuditReport(
    string Username,
    AuditScore Score,
    RoastVerdict Verdict,
    DateTimeOffset GeneratedAt,
    CommitSource Source);

public sealed record AuditRequest(string Username, bool UseDemo = false, bool ForceRefresh = false);

public sealed record AuditResult(
    AuditReport? Report,
    AuditError? Error = null,
    bool FromCache = false)
{
    public bool IsSuccess => Report is not null && Error is null;
}

public sealed record AuthResult(bool IsSuccess, string? Error = null);

public sealed record AuditSettings(bool UseAiRoast = false, string AiModel = "openrouter/free")
{
    private string aiModel = ValidateModel(AiModel);

    public string AiModel
    {
        get => aiModel;
        init => aiModel = ValidateModel(value);
    }

    private static string ValidateModel(string model) =>
        !string.IsNullOrWhiteSpace(model) && !model.Any(char.IsWhiteSpace) &&
        (model == "openrouter/free" || (model.Length > 5 && model.EndsWith(":free", StringComparison.Ordinal)))
            ? model
            : throw new ArgumentException("Only openrouter/free or model IDs ending in :free are allowed.", nameof(model));
}
