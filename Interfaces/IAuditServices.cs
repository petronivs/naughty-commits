using NaughtyCommits.Models;

namespace NaughtyCommits.Interfaces;

public interface IGitHubCommitService
{
    Task<CommitFetchResult> GetCommitsAsync(string username, CancellationToken cancellationToken = default);
    Task<RandomUserResult> GetRandomUserAsync(CancellationToken cancellationToken = default);
}

public interface ICommitScoringService
{
    AuditScore Score(IReadOnlyList<CommitRecord> commits);
}

public interface IRoastService
{
    Task<RoastVerdict> RoastAsync(string username, AuditScore score, CancellationToken cancellationToken = default);
}

public interface IAuthSettingsService
{
    Task<AuditSettings> GetSettingsAsync(CancellationToken cancellationToken = default);
    Task SaveSettingsAsync(AuditSettings settings, CancellationToken cancellationToken = default);
    Task<string?> GetApiKeyAsync(CancellationToken cancellationToken = default);
    Task SetApiKeyAsync(string? apiKey, CancellationToken cancellationToken = default);
    Task<AuthResult> StartSignInAsync(CancellationToken cancellationToken = default);
    Task<AuthResult> CompleteSignInAsync(CancellationToken cancellationToken = default);
}

public interface IAuditCache
{
    Task<AuditReport?> GetAsync(string username, bool useDemo, CancellationToken cancellationToken = default);
    Task SetAsync(AuditReport report, bool useDemo, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);
}

public interface IAuditService
{
    Task<AuditResult> AuditAsync(AuditRequest request, CancellationToken cancellationToken = default);
}

public interface IDemoAuditService
{
    Task<AuditReport> GetReportAsync(string username, CancellationToken cancellationToken = default);
}
