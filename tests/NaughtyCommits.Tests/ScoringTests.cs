using NaughtyCommits.Models;
using NaughtyCommits.Services;
using Xunit;

namespace NaughtyCommits.Tests;

public sealed class ScoringTests
{
    private readonly CommitScoringService scoring = new();
    internal static CommitRecord Commit(string message, string id = "1", DateTimeOffset? at = null,
        params string[] parents) => new($"test/repo:{id}", id, $"https://github.com/test/repo/commit/{id}",
        "test/repo", message, at ?? new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero), parents);

    [Theory]
    [InlineData(-1, NaughtyRank.SuspiciouslyNice)]
    [InlineData(0, NaughtyRank.SuspiciouslyNice)]
    [InlineData(24, NaughtyRank.SuspiciouslyNice)]
    [InlineData(25, NaughtyRank.LumpOfCoal)]
    [InlineData(49, NaughtyRank.LumpOfCoal)]
    [InlineData(50, NaughtyRank.BirchSwitch)]
    [InlineData(74, NaughtyRank.BirchSwitch)]
    [InlineData(75, NaughtyRank.InTheSack)]
    [InlineData(100, NaughtyRank.InTheSack)]
    [InlineData(101, NaughtyRank.InTheSack)]
    public void Rank_boundaries_are_inclusive(int score, NaughtyRank expected) =>
        Assert.Equal(expected, NaughtyRanks.FromScore(score));

    [Theory]
    [InlineData("fix", 55)]
    [InlineData("wip", 55)]
    [InlineData("stuff", 55)]
    [InlineData("asdf", 55)]
    [InlineData("tiny", 30)]
    [InlineData("123456789", 30)]
    [InlineData("1234567890", 10)]
    [InlineData("UPDATE ROUTES", 25)]
    [InlineData("damn these routes", 30)]
    [InlineData("feat: validate routes", 0)]
    [InlineData("Document the fallback behavior for invalid delivery addresses", 0)]
    public void Message_rules_have_deterministic_points(string message, int expected)
    {
        var result = scoring.Score([Commit(message)]);
        Assert.Equal(expected, result.Score);
        Assert.Equal(expected, Assert.Single(result.WorstCommits).NaughtyPoints);
        Assert.Equal(1, result.EvaluatedCommitCount);
        Assert.Equal(NaughtyRanks.FromScore(expected), result.Rank);
        Assert.False(string.IsNullOrWhiteSpace(result.WorstCommits[0].Comment));
    }

    [Fact]
    public void Only_first_line_is_scored() =>
        Assert.Equal(scoring.Score([Commit("feat: validate routes")]).Score,
            scoring.Score([Commit("feat: validate routes\r\nFIX SHIT WIP")]).Score);

    [Theory]
    [InlineData(0, 10)]
    [InlineData(4, 10)]
    [InlineData(5, 0)]
    [InlineData(23, 0)]
    public void Night_uses_authors_offset_not_utc(int hour, int penalty)
    {
        var local = new DateTimeOffset(2026, 12, 9, hour, 0, 0, TimeSpan.FromHours(-8));
        Assert.Equal(10 + penalty, scoring.Score([Commit("Update routes", at: local)]).Score);
    }

    [Fact]
    public void Daytime_author_is_not_penalized_when_utc_is_night()
    {
        var at = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.FromHours(10));
        Assert.Equal(2, at.UtcDateTime.Hour);
        Assert.Equal(10, scoring.Score([Commit("Update routes", at: at)]).Score);
    }

    [Fact]
    public void Consecutive_near_duplicates_ignore_merges()
    {
        var result = scoring.Score([
            Commit("Update route table", "1"),
            Commit("Merge branch winter", "merge", parents: ["a", "b"]),
            Commit("Update route tables", "2")]);
        Assert.Equal(2, result.EvaluatedCommitCount);
        Assert.Equal(30, result.WorstCommits[0].NaughtyPoints);
        Assert.Equal("test/repo:2", result.WorstCommits[0].Commit.Id);
        Assert.Equal(20, result.Score);
    }

    [Fact]
    public void Nonconsecutive_messages_do_not_get_duplicate_penalty()
    {
        var result = scoring.Score([Commit("Update route table", "1"),
            Commit("Document retry policies", "2"), Commit("Update route table", "3")]);
        Assert.All(result.WorstCommits, commit => Assert.Equal(10, commit.NaughtyPoints));
    }

    [Fact]
    public void Worst_three_ties_preserve_input_order_and_skip_merges()
    {
        var result = scoring.Score([Commit("aaaa", "a"), Commit("bbbb", "b"),
            Commit("cccc", "c"), Commit("dddd", "d"), Commit("fix", "merge", parents: ["a", "b"])]);
        Assert.Equal(4, result.EvaluatedCommitCount);
        Assert.Equal(new[] { "test/repo:a", "test/repo:b", "test/repo:c" },
            result.WorstCommits.Select(c => c.Commit.Id));
    }

    [Fact]
    public void Empty_and_merge_only_are_zero()
    {
        Assert.Equal(0, scoring.Score([]).Score);
        var result = scoring.Score([Commit("Merge pull request #1")]);
        Assert.Equal(0, result.EvaluatedCommitCount);
        Assert.Empty(result.WorstCommits);
        Assert.Equal(0, result.Score);
    }

    [Fact]
    public void Score_is_clamped_and_repeatable()
    {
        var commits = Enumerable.Range(0, 20).Select(i => Commit("FIX SHIT", i.ToString(),
            new DateTimeOffset(2026, 12, 9, 2, 0, 0, TimeSpan.Zero))).ToArray();
        var result = scoring.Score(commits);
        Assert.InRange(result.Score, 0, 100);
        Assert.All(result.WorstCommits, c => Assert.InRange(c.NaughtyPoints, 0, 100));
        Assert.Equal(result.Score, scoring.Score(commits).Score);
        Assert.Equal(result.WorstCommits.Select(c => c.Commit.Id),
            scoring.Score(commits).WorstCommits.Select(c => c.Commit.Id));
    }
}
