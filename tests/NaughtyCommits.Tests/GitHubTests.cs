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
    public async Task Random_user_uses_one_absolute_public_bounded_request_and_only_valid_User_logins()
    {
        var (service, handler) = Service(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Null(request.Headers.Authorization);
            Assert.DoesNotContain("OpenRouter", request.Headers.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal("2022-11-28", Assert.Single(request.Headers.GetValues("X-GitHub-Api-Version")));
            var uri = request.RequestUri!;
            Assert.Equal("https://api.github.com/users", uri.GetLeftPart(UriPartial.Path));
            var query = uri.Query.TrimStart('?').Split('&').Select(part => part.Split('=', 2))
                .ToDictionary(part => part[0], part => part[1]);
            Assert.Equal(2, query.Count);
            Assert.Equal("20", query["per_page"].ToString());
            Assert.InRange(int.Parse(query["since"].ToString()), 0, 99_999_999);
            return Json("""
                [{"type":"Organization","login":"an-organization"},{"type":"Bot","login":"bot"},
                 {"type":"User","login":"bad--login"},{"type":"User","login":"https://github.com/wrong"},
                 {"type":"User","login":" leading-space"},{"type":"User","login":null},
                 {"type":"User","login":42},{"login":"missing-type"},{"type":"user","login":"wrong-case"},
                 null,{"type":"User","login":"Valid-User"}]
                """);
        });
        var result = await service.GetRandomUserAsync();
        Assert.True(result.IsSuccess);
        Assert.Equal("Valid-User", result.Username);
        Assert.Null(result.Error);
        Assert.Single(handler.Urls);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""[{"type":"Organization","login":"org"},{"type":"User","login":"bad--name"}]""")]
    public async Task Random_user_empty_or_ineligible_sample_is_explicit_failure_without_fallback(string body)
    {
        var (service, handler) = Service(_ => Json(body));
        var result = await service.GetRandomUserAsync();
        Assert.False(result.IsSuccess);
        Assert.Null(result.Username);
        Assert.Equal(AuditErrorKind.Unexpected, result.Error!.Kind);
        Assert.Contains("No public souls", result.Error.Message);
        Assert.Single(handler.Urls);
    }

    [Fact]
    public async Task Random_user_does_not_scan_beyond_requested_sample()
    {
        var body = "[" + string.Join(",", Enumerable.Repeat("""{"type":"Bot","login":"bot"}""", 20)) +
            """,{"type":"User","login":"outside-sample"}]""";
        var (service, handler) = Service(_ => Json(body));
        Assert.False((await service.GetRandomUserAsync()).IsSuccess);
        Assert.Single(handler.Urls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Random_user_rate_limit_is_typed_with_retry_and_no_retry_requests(HttpStatusCode status)
    {
        var (service, handler) = Service(_ =>
        {
            var response = Json("{}", status);
            response.Headers.RetryAfter = new(DateTimeOffset.FromUnixTimeSeconds(1800000000));
            return response;
        });
        var result = await service.GetRandomUserAsync();
        Assert.False(result.IsSuccess);
        Assert.Null(result.Username);
        Assert.Equal(AuditErrorKind.RateLimited, result.Error!.Kind);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1800000000), result.Error.RetryAt);
        Assert.Single(handler.Urls);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not json")]
    public async Task Random_user_bad_payload_is_safe_typed_failure(string body)
    {
        var (service, handler) = Service(_ => Json(body));
        var result = await service.GetRandomUserAsync();
        Assert.False(result.IsSuccess);
        Assert.Null(result.Username);
        Assert.Equal(AuditErrorKind.Unexpected, result.Error!.Kind);
        Assert.Contains("unreadable guest list", result.Error.Message);
        Assert.Single(handler.Urls);
    }

    [Fact]
    public async Task Random_user_unavailable_is_not_replaced_by_a_demo_name()
    {
        var (service, handler) = Service(_ => Json("PRIVATE_DETAIL", HttpStatusCode.ServiceUnavailable));
        var result = await service.GetRandomUserAsync();
        Assert.Null(result.Username);
        Assert.Equal(AuditErrorKind.Unexpected, result.Error!.Kind);
        Assert.DoesNotContain("PRIVATE_DETAIL", result.Error.Message);
        Assert.Single(handler.Urls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Random_user_offline_or_client_timeout_is_typed_without_retry(bool timeout)
    {
        var (service, handler) = Service(_ => throw (timeout
            ? new TaskCanceledException("PRIVATE_DETAIL") : new HttpRequestException("PRIVATE_DETAIL")));
        var result = await service.GetRandomUserAsync();
        Assert.False(result.IsSuccess);
        Assert.Null(result.Username);
        Assert.Equal(AuditErrorKind.Offline, result.Error!.Kind);
        Assert.DoesNotContain("PRIVATE_DETAIL", result.Error.Message);
        Assert.Single(handler.Urls);
    }

    [Fact]
    public async Task Random_user_caller_cancellation_propagates()
    {
        using var cancellation = new CancellationTokenSource();
        var (service, handler) = Service(_ =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetRandomUserAsync(cancellation.Token));
        Assert.Single(handler.Urls);
    }

    [Fact]
    public async Task Random_user_pre_cancelled_call_makes_no_request()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var (service, handler) = Service();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetRandomUserAsync(cancellation.Token));
        Assert.Empty(handler.Urls);
    }

    [Fact]
    public async Task Username_normalization_uses_query_safe_login_after_population()
    {
        var (service, handler) = Service(_ => Json($"{{\"items\":[{CommitJson}]}}"));
        Assert.True((await service.GetCommitsAsync(" \t@Valid-User \t")).IsSuccess);
        Assert.Contains("q=author:Valid-User&", Assert.Single(handler.Urls));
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
