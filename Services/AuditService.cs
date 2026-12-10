using System.Text.RegularExpressions;
using NaughtyCommits.Interfaces;
using NaughtyCommits.Models;

namespace NaughtyCommits.Services;

public sealed class AuditService(
    IGitHubCommitService github, ICommitScoringService scoring, IRoastService roast,
    IAuditCache cache, IDemoAuditService demo) : IAuditService
{
    internal static string Normalize(string username) => (username ?? "").Trim().TrimStart('@');
    internal static bool IsValid(string username) =>
        Regex.IsMatch(username, @"^[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,37}[a-zA-Z0-9])?$") &&
        !username.Contains("--", StringComparison.Ordinal);

    public async Task<AuditResult> AuditAsync(AuditRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var username = Normalize(request.Username);
        if (request.UseDemo && username.Length == 0) username = "winter-goblin";
        if (!IsValid(username))
            return new(null, new(AuditErrorKind.InvalidUsername, "That name will not fit the ledger. Enter a GitHub username, not a URL."));
        if (!request.ForceRefresh && await cache.GetAsync(username, request.UseDemo, cancellationToken) is { } cached)
        {
            if (request.UseDemo) return new(cached, FromCache: true);
            // Cache GitHub evidence, not the authentication/settings-dependent verdict.
            var refreshed = cached with
            {
                Username = username,
                Verdict = await roast.RoastAsync(username, cached.Score, cancellationToken),
                GeneratedAt = DateTimeOffset.UtcNow
            };
            await cache.SetAsync(refreshed, false, cancellationToken);
            return new(refreshed, FromCache: true);
        }
        AuditReport report;
        if (request.UseDemo) report = await demo.GetReportAsync(username, cancellationToken);
        else
        {
            var fetched = await github.GetCommitsAsync(username, cancellationToken);
            if (!fetched.IsSuccess) return new(null, fetched.Error);
            var score = scoring.Score(fetched.Commits);
            report = new(username, score, await roast.RoastAsync(username, score, cancellationToken),
                DateTimeOffset.UtcNow, fetched.Source);
        }
        await cache.SetAsync(report, request.UseDemo, cancellationToken);
        return new(report);
    }
}

public sealed class AuditCache : IAuditCache
{
    private readonly Dictionary<string, AuditReport> reports = new(StringComparer.OrdinalIgnoreCase);
    public Task<AuditReport?> GetAsync(string username, bool useDemo, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(reports.GetValueOrDefault($"{useDemo}:{AuditService.Normalize(username)}"));
    }
    public Task SetAsync(AuditReport report, bool useDemo, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        reports[$"{useDemo}:{AuditService.Normalize(report.Username)}"] = report;
        return Task.CompletedTask;
    }
    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        reports.Clear();
        return Task.CompletedTask;
    }
}

public sealed class DemoAuditService(ICommitScoringService scoring) : IDemoAuditService
{
    public Task<AuditReport> GetReportAsync(string username, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var messages = new[] { "FIX STUFF", "fix stuff!", "WIP", "asdf", "feat(sleigh): validate delivery routes before departure" };
        var commits = messages.Select((message, index) => new CommitRecord(
            $"winter-workshop/sleigh:{index + 1:D40}", $"{index + 1:D40}",
            "", "winter-workshop/sleigh", message,
            new DateTimeOffset(2026, 12, 6, 2, index * 7, 0, TimeSpan.FromHours(-6)), ["fictional-parent"])).ToArray();
        var score = scoring.Score(commits);
        var verdict = new RoastVerdict(
            "I opened the workshop ledger and found FIX STUFF, its echo, and a WIP wearing a false moustache. Even the reindeer leave clearer tracks. One proper message cannot hide this festive procession of mystery parcels.",
            "Rewrite three vague subjects: name the change, explain its purpose, and let the next keeper sleep.",
            false,
            score.WorstCommits.Select((c, i) => new RoastCommitComment(c.Commit.Id, i switch
            {
                0 => "A shouted mystery parcel, delivered after midnight. How traditional.",
                1 => "The same bell, rung twice, explains nothing twice.",
                _ => "Three letters do not constitute a winter chronicle."
            })).ToArray());
        return Task.FromResult(new AuditReport(username, score, verdict, DateTimeOffset.UtcNow, CommitSource.Demo));
    }
}
