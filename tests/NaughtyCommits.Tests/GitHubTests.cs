using System.Net;
using NaughtyCommits.Models;
using NaughtyCommits.Services;
using Xunit;

namespace NaughtyCommits.Tests;

public sealed class GitHubTests
{
    private const string CommitJson = """
        {"sha":"abc","html_url":"https://github.com/test/repo/commit/abc",
        "repository":{"full_name":"test/repo"},"parents":[{"sha":"parent"}],
        "commit":{"message":"feat: route parcels\nOriginal body","author":{"date":"2026-12-09T02:30:00-08:00"}}}
        """;
    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body) };
    private static (GitHubCommitService service, FakeHttp handler) Service(params Func<HttpRequestMessage, HttpResponseMessage>[] replies)
    {
        var handler = new FakeHttp(replies);
        return (new(new HttpClient(handler) { BaseAddress = new("https://petronivs.github.io/naughty-commits/") }), handler);
    }

    [Fact]
    public async Task Search_uses_absolute_public_api_and_preserves_original_commit()
    {
        var (service, handler) = Service(_ => Json($"{{\"items\":[{CommitJson}]}}"));
        var result = await service.GetCommitsAsync("test");
        Assert.True(result.IsSuccess);
        Assert.Equal(CommitSource.Search, result.Source);
        var commit = Assert.Single(result.Commits);
        Assert.Equal("test/repo:abc", commit.Id);
        Assert.Equal("feat: route parcels\nOriginal body", commit.Message);
        Assert.Equal(TimeSpan.FromHours(-8), commit.AuthoredAt.Offset);
        Assert.Equal(new[] { "parent" }, commit.ParentShas);
        Assert.Contains("sort=author-date&order=desc&per_page=50", Assert.Single(handler.Urls));
        Assert.StartsWith("https://api.github.com/search/commits?", handler.Urls[0]);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, AuditErrorKind.NoCommits)]
    [InlineData(HttpStatusCode.NotFound, AuditErrorKind.UnknownUser)]
    public async Task Empty_search_distinguishes_existing_and_unknown_user(HttpStatusCode status, AuditErrorKind expected)
    {
        var (service, _) = Service(_ => Json("""{"items":[]}"""), _ => Json("{}", status));
        var result = await service.GetCommitsAsync("test");
        Assert.False(result.IsSuccess);
        Assert.Equal(expected, result.Error!.Kind);
        Assert.Empty(result.Commits);
    }

    [Fact]
    public async Task Rate_limit_preserves_retry_time_and_never_falls_back()
    {
        var (service, handler) = Service(_ =>
        {
            var response = Json("{}", HttpStatusCode.Forbidden);
            response.Headers.TryAddWithoutValidation("X-RateLimit-Reset", "1800000000");
            return response;
        });
        var result = await service.GetCommitsAsync("test");
        Assert.Equal(AuditErrorKind.RateLimited, result.Error!.Kind);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1800000000), result.Error.RetryAt);
        Assert.Single(handler.Urls);
    }

    [Fact]
    public async Task Failed_search_uses_repository_fallback()
    {
        var (service, handler) = Service(
            _ => Json("{}", HttpStatusCode.ServiceUnavailable),
            _ => Json("""[{"full_name":"test/repo"}]"""),
            _ => Json($"[{CommitJson}]"));
        var result = await service.GetCommitsAsync("test");
        Assert.True(result.IsSuccess);
        Assert.Equal(CommitSource.RepositoryFallback, result.Source);
        Assert.Single(result.Commits);
        Assert.Contains("/users/test/repos?sort=pushed&direction=desc&per_page=3", handler.Urls[1]);
        Assert.Contains("/repos/test/repo/commits?author=test&per_page=50", handler.Urls[2]);
        Assert.All(handler.Urls, url => Assert.DoesNotContain("/events", url));
    }

    [Fact]
    public async Task Offline_is_typed_and_invalid_username_never_calls_http()
    {
        var (service, handler) = Service(_ => throw new HttpRequestException(), _ => throw new HttpRequestException());
        Assert.Equal(AuditErrorKind.Offline, (await service.GetCommitsAsync("test")).Error!.Kind);
        var count = handler.Urls.Count;
        Assert.Equal(AuditErrorKind.InvalidUsername, (await service.GetCommitsAsync("https://github.com/test")).Error!.Kind);
        Assert.Equal(count, handler.Urls.Count);
    }

    [Fact]
    public async Task Cancellation_propagates()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var (service, _) = Service(_ => throw new OperationCanceledException(cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetCommitsAsync("test", cancellation.Token));
    }

    internal sealed class FakeHttp(params Func<HttpRequestMessage, HttpResponseMessage>[] replies) : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Null(request.Headers.Authorization);
            Assert.Contains("application/vnd.github+json", request.Headers.Accept.ToString());
            Urls.Add(request.RequestUri!.AbsoluteUri);
            Assert.True(Urls.Count <= replies.Length, "Unexpected HTTP request: " + request.RequestUri);
            return Task.FromResult(replies[Urls.Count - 1](request));
        }
    }
}
