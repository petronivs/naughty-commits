using System.Text.Json;
using NaughtyCommits.Models;
using NaughtyCommits.Services;
using Xunit;

namespace NaughtyCommits.Tests;

public sealed class ParserTests
{
    private static readonly CommitRecord[] Allowed = [ScoringTests.Commit("fix")];
    private const string Valid = """{"roast":"A mysterious parcel.","penance":"Write a useful subject.","worst":[{"commitId":"test/repo:1","comment":"Name the change."}]}""";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Parses_plain_and_fenced_json(bool fenced)
    {
        var result = AiResponseParser.Parse(fenced ? $"```json\n{Valid}\n```" : Valid, Allowed);
        Assert.Equal("A mysterious parcel.", result.Roast);
        Assert.Equal("Write a useful subject.", result.Penance);
        Assert.False(result.IsFallback);
        Assert.Equal("test/repo:1", Assert.Single(result.CommitComments!).CommitId);
    }

    [Fact]
    public void Unknown_and_duplicate_ids_are_dropped()
    {
        var result = AiResponseParser.Parse("""
            {"roast":"A parcel.","penance":"Write clearly.","worst":[
            {"commitId":"unknown","comment":"Ignore this."},
            {"commitId":"test/repo:1","comment":"First comment."},
            {"commitId":"test/repo:1","comment":"Duplicate comment."}]}
            """, Allowed);
        Assert.Equal(new RoastCommitComment("test/repo:1", "First comment."),
            Assert.Single(result.CommitComments!));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"roast":42,"penance":"Try.","worst":[]}""")]
    [InlineData("""{"roast":"Try.","penance":"","worst":[]}""")]
    [InlineData("""{"roast":"Try.","penance":"Try.","worst":{}}""")]
    [InlineData("""{"roast":"Try.","penance":"Try.","worst":[null]}""")]
    [InlineData("""{"roast":"Try.","penance":"Try.","worst":[{"commitId":"test/repo:1","comment":42}]}""")]
    [InlineData("```xml\n{}\n```")]
    [InlineData("```json\n{}")]
    public void Invalid_shapes_throw_json_exception(string json) =>
        Assert.ThrowsAny<JsonException>(() => AiResponseParser.Parse(json, Allowed));

    [Fact]
    public void Santa_maps_only_best_ids_deduplicates_and_preserves_krampus()
    {
        var result = AiResponseParser.Parse("""
            ```json
            {"roast":"A parcel.","penance":"Write clearly.","worst":[
            {"commitId":"test/repo:2","comment":"Wrong voice."},
            {"commitId":"test/repo:1","comment":"Krampus stays."}],
            "best":[null,{"commitId":"test/repo:1","comment":"Wrong voice."},
            {"commitId":"unknown","comment":"Unknown."},
            {"commitId":"test/repo:2","comment":42},
            {"commitId":"test/repo:2","comment":"Santa approves the label."},
            {"commitId":"test/repo:2","comment":"Duplicate."}]}
            ```
            """, Allowed, [ScoringTests.Commit("docs: winter ledger", "2")]);
        Assert.Equal("Krampus stays.", Assert.Single(result.CommitComments!).Comment);
        Assert.Equal(new RoastCommitComment("test/repo:2", "Santa approves the label."),
            Assert.Single(result.BestCommitComments!));
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"best\":null")]
    [InlineData(",\"best\":{}")]
    [InlineData(",\"best\":[{\"commitId\":\"test/repo:1\",\"comment\":\"<b></b>\"}]")]
    public void Missing_or_invalid_santa_keeps_legacy_krampus(string best)
    {
        var result = AiResponseParser.Parse(Valid[..^1] + best + "}", Allowed, Allowed);
        Assert.Single(result.CommitComments!);
        Assert.Empty(result.BestCommitComments!);
        Assert.False(result.IsFallback);
    }

    [Fact]
    public void Each_voice_has_its_own_word_budget_and_three_comment_limit()
    {
        var commits = Enumerable.Range(1, 4).Select(id => ScoringTests.Commit("fix", id.ToString())).ToArray();
        var words = string.Join(" ", Enumerable.Repeat("word", 100));
        var entries = commits.Select(c => new { commitId = c.Id, comment = words }).ToArray();
        var result = AiResponseParser.Parse(JsonSerializer.Serialize(new
        { roast = words, penance = words, worst = entries, best = entries }), commits, commits);
        Assert.Equal(3, result.CommitComments!.Count);
        Assert.Equal(3, result.BestCommitComments!.Count);
        Assert.Equal(110, result.Roast.Split(' ').Length + result.Penance.Split(' ').Length +
            result.CommitComments.Sum(c => c.Comment.Split(' ').Length));
        Assert.Equal(60, result.BestCommitComments.Sum(c => c.Comment.Split(' ').Length));
    }

    [Fact]
    public void Excessive_payload_or_text_is_rejected()
    {
        Assert.Throws<JsonException>(() => AiResponseParser.Parse(new string('x', 24001), Allowed));
        var json = JsonSerializer.Serialize(new { roast = new string('x', 8001), penance = "Try.", worst = Array.Empty<object>() });
        Assert.Throws<JsonException>(() => AiResponseParser.Parse(json, Allowed));
    }

    [Fact]
    public void Prose_is_plain_and_bounded()
    {
        var words = string.Join(" ", Enumerable.Repeat("word", 100));
        var result = AiResponseParser.Parse(JsonSerializer.Serialize(new
        {
            roast = $"<b>{words}</b>",
            penance = words,
            worst = new[] { new { commitId = "test/repo:1", comment = words } }
        }), Allowed);
        Assert.Equal(45, result.Roast.Split(' ').Length);
        Assert.Equal(20, result.Penance.Split(' ').Length);
        Assert.Equal(15, Assert.Single(result.CommitComments!).Comment.Split(' ').Length);
        Assert.DoesNotContain("<", result.Roast);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Missing_or_unknown_ai_comments_keep_effective_ui_prose_under_120_words(bool unknownOnly)
    {
        var commits = Enumerable.Range(1, 4).Select(id => ScoringTests.Commit("FIX SHIT", id.ToString(),
            new DateTimeOffset(2026, 12, 9, 2, 0, 0, TimeSpan.FromHours(-8)))).ToArray();
        var score = new CommitScoringService().Score(commits);
        var words = string.Join(" ", Enumerable.Repeat("word", 100));
        var result = AiResponseParser.Parse(JsonSerializer.Serialize(new
        {
            roast = words,
            penance = words,
            worst = unknownOnly ? new[] { new { commitId = "unknown", comment = words } } : []
        }), score.WorstCommits.Select(c => c.Commit).ToArray());
        var effectiveComments = score.WorstCommits.Select(commit =>
            result.CommitComments?.FirstOrDefault(comment => comment.CommitId == commit.Commit.Id)?.Comment ?? commit.Comment);
        var effectiveProse = string.Join(" ", new[] { result.Roast, result.Penance }.Concat(effectiveComments));
        Assert.True(effectiveProse.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 120,
            "The rendered roast, fallback evidence comments and penance must stay under 120 words.");
    }
}
