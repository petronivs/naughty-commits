using NaughtyCommits.Interfaces;
using NaughtyCommits.Models;
using NaughtyCommits.Services;
using Xunit;

namespace NaughtyCommits.Tests;

public sealed class AuditTests
{
    [Fact]
    public async Task Demo_pipeline_never_calls_live_dependencies_and_is_cached_separately()
    {
        var scoring = new CommitScoringService();
        var cache = new AuditCache();
        var service = new AuditService(new ForbiddenGitHub(), scoring, new ForbiddenRoast(), cache, new DemoAuditService(scoring));
        var first = await service.AuditAsync(new("Example", UseDemo: true));
        Assert.True(first.IsSuccess);
        Assert.False(first.FromCache);
        Assert.Equal(CommitSource.Demo, first.Report!.Source);
        Assert.NotEmpty(first.Report.Score.WorstCommits);
        Assert.Equal(3, first.Report.Score.BestCommits.Count);
        Assert.Equal("feat(sleigh): validate delivery routes before departure",
            first.Report.Score.BestCommits[0].Commit.FirstLine);
        Assert.Contains("conventional prefix", first.Report.Score.BestCommits[0].Comment);
        Assert.All(first.Report.Score.BestCommits, c => Assert.Equal("winter-workshop/sleigh", c.Commit.Repository));
        Assert.All(first.Report.Score.WorstCommits, c => Assert.Equal("winter-workshop/sleigh", c.Commit.Repository));
        var second = await service.AuditAsync(new("example", UseDemo: true));
        Assert.True(second.FromCache);
        Assert.Same(first.Report, second.Report);
        Assert.Null(await cache.GetAsync("example", false));
        Assert.False((await service.AuditAsync(new("Example", UseDemo: true, ForceRefresh: true))).FromCache);
        await cache.ClearAsync();
        Assert.Null(await cache.GetAsync("example", true));
    }

    [Fact]
    public async Task Invalid_user_returns_error_before_any_live_dependency()
    {
        var scoring = new CommitScoringService();
        var service = new AuditService(new ForbiddenGitHub(), scoring, new ForbiddenRoast(), new AuditCache(), new DemoAuditService(scoring));
        var result = await service.AuditAsync(new("not a user"));
        Assert.False(result.IsSuccess);
        Assert.Null(result.Report);
        Assert.Equal(AuditErrorKind.InvalidUsername, result.Error!.Kind);
    }

    private sealed class ForbiddenGitHub : IGitHubCommitService
    {
        public Task<RandomUserResult> GetRandomUserAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Demo must never pick a GitHub user.");
        public Task<CommitFetchResult> GetCommitsAsync(string username, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Demo must never fetch GitHub.");
    }
    private sealed class ForbiddenRoast : IRoastService
    {
        public Task<RoastVerdict> RoastAsync(string username, AuditScore score, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Demo must never request AI or authentication.");
    }
}
