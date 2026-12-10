using System.Net;
using System.Text.Json;
using NaughtyCommits.Interfaces;
using NaughtyCommits.Models;
using NaughtyCommits.Services;
using Xunit;

namespace NaughtyCommits.Tests;

public sealed class RoastTests
{
    private static AuditScore Score => new CommitScoringService().Score([ScoringTests.Commit("fix")]);

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, " ")]
    public async Task Disabled_or_keyless_ai_returns_useful_fallback_without_http(bool enabled, string? key)
    {
        var handler = new Handler(_ => throw new InvalidOperationException("No-key roast must not make HTTP requests."));
        var service = new RoastService(new HttpClient(handler), new Auth(new(enabled), key));
        var result = await service.RoastAsync("test", Score);
        Assert.True(result.IsFallback);
        Assert.False(string.IsNullOrWhiteSpace(result.Roast));
        Assert.False(string.IsNullOrWhiteSpace(result.Penance));
        Assert.Equal("test/repo:1", Assert.Single(result.CommitComments!).CommitId);
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task Ai_uses_fixed_endpoint_free_model_and_bounded_known_commits()
    {
        var handler = new Handler(async request =>
        {
            Assert.Equal("https://openrouter.ai/api/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Assert.Equal("openrouter/free", body.RootElement.GetProperty("model").GetString());
            var user = body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
            using var data = JsonDocument.Parse(user);
            var commits = data.RootElement.GetProperty("commits");
            Assert.Equal(1, commits.GetArrayLength());
            Assert.Equal("test/repo:1", commits[0].GetProperty("commitId").GetString());
            var content = """{"roast":"A mystery parcel.","penance":"Write clearly.","worst":[{"commitId":"test/repo:1","comment":"Name the change."}]}""";
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    choices = new[] { new { message = new { content } } }
                }))
            };
        });
        var service = new RoastService(new HttpClient(handler), new Auth(new(true), "test-only-placeholder"));
        var result = await service.RoastAsync("test", Score);
        Assert.False(result.IsFallback);
        Assert.Equal("Name the change.", Assert.Single(result.CommitComments!).Comment);
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task Both_voices_share_one_deduplicated_request_with_separate_role_schemas_and_unchanged_scores()
    {
        var score = new CommitScoringService().Score(Enumerable.Range(1, 10)
            .Select(i => ScoringTests.Commit(i < 5 ? "fix" : "docs: winter ledger", i.ToString())).ToArray());
        var originalPoints = score.WorstCommits.Concat(score.BestCommits).Select(c => c.NaughtyPoints).ToArray();
        var handler = new Handler(async request =>
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            using var data = JsonDocument.Parse(body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            var sample = data.RootElement.GetProperty("commits").EnumerateArray().Select(c => c.GetProperty("commitId").GetString()).ToArray();
            Assert.InRange(sample.Length, 1, 6);
            Assert.Equal(sample.Length, sample.Distinct().Count());
            var schema = body.RootElement.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema");
            Assert.Contains("best", schema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
            foreach (var (role, targets) in new[] { ("worst", score.WorstCommits), ("best", score.BestCommits) })
            {
                Assert.Equal(targets.Select(c => c.Commit.Id), data.RootElement.GetProperty(role + "CommitIds").EnumerateArray().Select(x => x.GetString()));
                Assert.Equal(targets.Select(c => c.Commit.Id), schema.GetProperty("properties").GetProperty(role)
                    .GetProperty("items").GetProperty("properties").GetProperty("commitId").GetProperty("enum").EnumerateArray().Select(x => x.GetString()));
            }
            var content = JsonSerializer.Serialize(new { roast = "Krampus rings.", penance = "Label parcels.",
                worst = score.WorstCommits.Select(c => new { commitId = c.Commit.Id, comment = "A mystery parcel." }),
                best = score.BestCommits.Select(c => new { commitId = c.Commit.Id, comment = "Santa appreciates this label." }) });
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } })) };
        });
        var result = await new RoastService(new HttpClient(handler), new Auth(new(true), "test-only-placeholder")).RoastAsync("test", score);
        Assert.Equal(1, handler.Count);
        Assert.Equal(3, result.CommitComments!.Count);
        Assert.Equal(3, result.BestCommitComments!.Count);
        Assert.Equal(originalPoints, score.WorstCommits.Concat(score.BestCommits).Select(c => c.NaughtyPoints));
    }

    [Fact]
    public async Task Invalid_ai_response_retries_once_then_falls_back()
    {
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"choices":[{"message":{"content":"not JSON"}}]}""")
        }));
        var service = new RoastService(new HttpClient(handler), new Auth(new(true), "test-only-placeholder"));
        var result = await service.RoastAsync("test", Score);
        Assert.True(result.IsFallback);
        Assert.NotEmpty(result.Penance);
        Assert.Equal(2, handler.Count);
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Count { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            return respond(request);
        }
    }

    private sealed class Auth(AuditSettings settings, string? key) : IAuthSettingsService
    {
        public Task<AuditSettings> GetSettingsAsync(CancellationToken cancellationToken = default) => Task.FromResult(settings);
        public Task<string?> GetApiKeyAsync(CancellationToken cancellationToken = default) => Task.FromResult(key);
        public Task SaveSettingsAsync(AuditSettings value, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetApiKeyAsync(string? value, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthResult> StartSignInAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthResult> CompleteSignInAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
