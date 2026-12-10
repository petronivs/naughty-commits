using NaughtyCommits.Models;
using NaughtyCommits.Services;
using Xunit;
using static NaughtyCommits.Tests.ScoringTests;

namespace NaughtyCommits.Tests;

public sealed class SantaTests
{
    private readonly CommitScoringService scoring = new();

    [Fact]
    public void Best_three_are_ascending_stable_and_leave_overall_and_worst_unchanged()
    {
        var result = scoring.Score([
            Commit("fix", "bad"), Commit("Update routes", "ordinary"),
            Commit("feat: validate parcels", "nice1"), Commit("docs: winter ledger", "nice2"),
            Commit("test: check gifts", "nice3"), Commit("wip", "parent-merge", parents: ["a", "b"]),
            Commit("MERGE winter ledger", "subject-merge")]);

        Assert.Equal(5, result.EvaluatedCommitCount);
        Assert.Equal(13, result.Score);
        Assert.Equal(NaughtyRank.SuspiciouslyNice, result.Rank);
        Assert.Equal(new[] { "nice1", "nice2", "nice3" }, result.BestCommits.Select(c => c.Commit.Sha));
        Assert.Equal(new[] { 0, 0, 0 }, result.BestCommits.Select(c => c.NaughtyPoints));
        Assert.Equal(new[] { "bad", "ordinary", "nice1" }, result.WorstCommits.Select(c => c.Commit.Sha));
        Assert.Equal(new[] { 55, 10, 0 }, result.WorstCommits.Select(c => c.NaughtyPoints));
        var worst = result.WorstCommits[2];
        var best = result.BestCommits[0];
        Assert.Equal(worst.Reasons, best.Reasons);
        Assert.Same(worst.Commit, best.Commit);
        Assert.Contains("Krampus", worst.Comment);
        Assert.Contains("Santa", best.Comment);
        Assert.NotEqual(worst.Comment, best.Comment);
    }

    [Fact]
    public void Best_order_is_by_points_not_input_order()
    {
        var result = scoring.Score([Commit("fix", "bad"), Commit("Update routes", "mid"),
            Commit("feat: validate parcels", "best"), Commit("tiny", "short")]);
        Assert.Equal(new[] { "best", "mid", "short" }, result.BestCommits.Select(c => c.Commit.Sha));
        Assert.Equal(new[] { 0, 10, 30 }, result.BestCommits.Select(c => c.NaughtyPoints));
    }

    [Theory]
    [InlineData("feat: validate routes", "conventional prefix", "descriptive-length")]
    [InlineData("Document the fallback behavior for invalid delivery addresses", "descriptive-length", "conventional prefix")]
    [InlineData("feat: validate delivery addresses before loading the sleigh", "descriptive-length subject and conventional prefix", "relative mercy")]
    [InlineData("fix", "relative mercy", "descriptive-length")]
    [InlineData("Update routes", "least naughty", "conventional prefix")]
    public void Santa_only_praises_earned_rule_evidence(string message, string expected, string forbidden)
    {
        var best = Assert.Single(scoring.Score([Commit(message)]).BestCommits);
        Assert.Contains(expected, best.Comment, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(forbidden, best.Comment, StringComparison.OrdinalIgnoreCase);
        Assert.InRange(best.Comment.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length, 1, 20);
    }

    [Fact]
    public void Small_and_empty_samples_are_honest_and_old_constructor_defaults_empty()
    {
        Assert.Empty(new AuditScore(0, NaughtyRank.SuspiciouslyNice, 0, []).BestCommits);
        Assert.Empty(scoring.Score([]).BestCommits);
        Assert.Empty(scoring.Score([Commit("Merge branch winter"), Commit("fix", parents: ["a", "b"])]).BestCommits);
        var result = scoring.Score([Commit("wip", "1"), Commit("asdf", "2")]);
        Assert.Equal(2, result.BestCommits.Count);
        Assert.Equal(result.WorstCommits.Select(c => c.Commit.Id), result.BestCommits.Select(c => c.Commit.Id));
        Assert.All(result.BestCommits, c => Assert.Contains("relative mercy", c.Comment));
    }
}
