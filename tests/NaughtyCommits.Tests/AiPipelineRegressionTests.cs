using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using NaughtyCommits.Interfaces;
using NaughtyCommits.Models;
using NaughtyCommits.Pages;
using NaughtyCommits.Services;
using Xunit;

namespace NaughtyCommits.Tests;

public sealed class AiPipelineRegressionTests
{
    private static readonly CommitRecord[] Commits =
    [
        ScoringTests.Commit("Update delivery routes", "a"),
        ScoringTests.Commit("Document winter fallback", "b"),
        ScoringTests.Commit("Refactor the bell service", "c")
    ];

    [Fact]
    public async Task Stored_key_enables_ai_and_same_user_rerun_reuses_evidence_not_old_verdict()
    {
        var browser = new Browser();
        var handler = new Handler((_, _) => Task.FromResult(Success()));
        using var http = new HttpClient(handler);
        await using var auth = new AuthSettingsService(browser, new Navigation(), http);
        var github = new GitHub();
        var scoring = new CommitScoringService();
        var service = new AuditService(github, scoring, new RoastService(http, auth),
            new AuditCache(), new DemoAuditService(scoring));

        var first = await service.AuditAsync(new("Example"));
        Assert.True(first.Report!.Verdict.IsFallback);
        Assert.Contains("AI disabled", first.Report.Verdict.Roast);
        Assert.Equal(0, handler.Count);

        await auth.SetApiKeyAsync("test-only-placeholder");
        Assert.True((await auth.GetSettingsAsync()).UseAiRoast);
        Assert.Equal(0, handler.Count); // Storage is not validation and transmits no commits.
        var second = await service.AuditAsync(new("example"));
        Assert.True(second.FromCache);
        Assert.False(second.Report!.Verdict.IsFallback);
        Assert.Equal(1, handler.Count);
        Assert.Equal(1, github.Count);
        Assert.Equal(new[] { "Routes need a map.", "A winter chronicle.", "A bell with purpose." },
            second.Report.Score.WorstCommits.Select(c =>
                second.Report.Verdict.CommitComments!.Single(comment => comment.CommitId == c.Commit.Id).Comment));

        await auth.SetApiKeyAsync("replacement-test-only-placeholder");
        Assert.False((await service.AuditAsync(new("EXAMPLE"))).Report!.Verdict.IsFallback);
        Assert.Equal(2, handler.Count);
        Assert.Equal(1, github.Count);
        await auth.SaveSettingsAsync(new(false));
        Assert.True((await service.AuditAsync(new("example"))).Report!.Verdict.IsFallback);
        Assert.Equal(2, handler.Count);
        await auth.SaveSettingsAsync(new(true, "provider/alternative:free"));
        await service.AuditAsync(new("example"));
        Assert.Equal("provider/alternative:free", handler.LastModel);
        Assert.Equal(3, handler.Count);
        Assert.Equal(1, github.Count);
        await auth.SetApiKeyAsync(null);
        Assert.False((await auth.GetSettingsAsync()).UseAiRoast);
        Assert.Null(await auth.GetApiKeyAsync());
    }

    [Theory]
    [InlineData(401, "HTTP 401", "Replace")]
    [InlineData(403, "HTTP 403", "permissions")]
    [InlineData(402, "HTTP 402", "account")]
    [InlineData(429, "HTTP 429", "Wait")]
    [InlineData(400, "HTTP 400", "free")]
    [InlineData(404, "HTTP 404", "free")]
    [InlineData(503, "HTTP 503", "retry")]
    public async Task Http_failure_is_actionable_safe_and_never_retried(int status, string code, string action)
    {
        var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent("PRIVATE_PROVIDER_DETAIL test-only-placeholder")
        }));
        var result = await EnabledRoast(handler);
        Assert.True(result.IsFallback);
        Assert.Contains(code, result.Roast);
        Assert.Contains(action, result.Roast, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PRIVATE_PROVIDER_DETAIL", result.Roast);
        Assert.DoesNotContain("test-only-placeholder", result.Roast);
        Assert.Equal(1, handler.Count);
        AssertBudget(result, new CommitScoringService().Score(Commits));
    }

    [Fact]
    public async Task Rate_limit_reports_safe_retry_after_seconds()
    {
        var handler = new Handler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(42));
            return Task.FromResult(response);
        });
        Assert.Contains("42 seconds", (await EnabledRoast(handler)).Roast);
        Assert.Equal(1, handler.Count);
    }

    [Theory]
    [InlineData(true, "25-second")]
    [InlineData(false, "network")]
    public async Task Timeout_and_transport_failure_are_visible_and_not_retried(bool timeout, string expected)
    {
        var handler = new Handler((_, token) =>
        {
            Assert.True(token.CanBeCanceled);
            return Task.FromException<HttpResponseMessage>(timeout
                ? new TaskCanceledException("PRIVATE_PROVIDER_DETAIL")
                : new HttpRequestException("PRIVATE_PROVIDER_DETAIL"));
        });
        var result = await EnabledRoast(handler);
        Assert.True(result.IsFallback);
        Assert.Contains(expected, result.Roast);
        Assert.DoesNotContain("PRIVATE_PROVIDER_DETAIL", result.Roast);
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task Bad_json_retries_once_but_second_failure_is_visible()
    {
        var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"choices":[{"message":{"content":"not-json"}}]}""")
        }));
        var result = await EnabledRoast(handler);
        Assert.True(result.IsFallback);
        Assert.Contains("invalid JSON after two attempts", result.Roast);
        Assert.Equal(2, handler.Count);
    }

    [Fact]
    public async Task Bad_json_then_valid_json_recovers_with_one_retry()
    {
        var attempts = 0;
        var handler = new Handler((_, _) => Task.FromResult(++attempts == 1
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") }
            : Success()));
        Assert.False((await EnabledRoast(handler)).IsFallback);
        Assert.Equal(2, handler.Count);
    }

    [Fact]
    public async Task Repeated_reasoning_budget_exhaustion_is_actionable_and_not_misclassified_as_bad_json()
    {
        var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {"choices":[{"finish_reason":"length","message":{"content":null}}],
                 "usage":{"completion_tokens":450,"completion_tokens_details":{"reasoning_tokens":450}}}
                """)
        }));
        var verdict = await EnabledRoast(handler);
        Assert.True(verdict.IsFallback);
        Assert.Contains("output/reasoning limit after two attempts", verdict.Roast);
        Assert.DoesNotContain("invalid JSON", verdict.Roast);
        Assert.Equal(2, handler.Count);
        AssertBudget(verdict, new CommitScoringService().Score(Commits));
    }

    [Fact]
    public async Task Caller_cancellation_propagates_instead_of_becoming_an_ai_timeout()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new Handler((_, token) =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(token);
        });
        var browser = new Browser();
        using var http = new HttpClient(handler);
        await using var auth = new AuthSettingsService(browser, new Navigation(), http);
        await auth.SetApiKeyAsync("test-only-placeholder");
        var roast = new RoastService(http, auth);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            roast.RoastAsync("example", new CommitScoringService().Score(Commits), cancellation.Token));
        Assert.Equal(1, handler.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelled_or_incomplete_oauth_callback_does_not_store_key_or_enable_ai(bool cancelled)
    {
        var browser = new Browser
        {
            Callback = cancelled
                ? new(null, null, "Sign-in cancelled. Please reconnect.")
                : new("incomplete-code", null, null)
        };
        var handler = new Handler((_, _) => throw new InvalidOperationException("Failed callback must not make HTTP requests."));
        using var http = new HttpClient(handler);
        await using var auth = new AuthSettingsService(browser, new Navigation(), http);
        var result = await auth.CompleteSignInAsync();
        Assert.False(result.IsSuccess);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.False((await auth.GetSettingsAsync()).UseAiRoast);
        Assert.Null(await auth.GetApiKeyAsync());
        Assert.Equal(0, handler.Count);
    }

    [Fact]
    public async Task Local_comments_describe_each_commit_and_obey_combined_voice_budget()
    {
        var scoring = new CommitScoringService();
        var score = scoring.Score(Commits);
        var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        var verdict = await EnabledRoast(handler);
        var comments = Assert.IsAssignableFrom<IReadOnlyList<RoastCommitComment>>(verdict.CommitComments);
        Assert.Equal(3, comments.Select(c => c.Comment).Distinct().Count());
        Assert.Contains("Update delivery routes", comments[0].Comment);
        Assert.Contains("Document winter fallback", comments[1].Comment);
        Assert.Contains("Refactor the bell service", comments[2].Comment);
        AssertBudget(verdict, score);
    }

    [Fact]
    public async Task Home_save_action_has_explicit_consent_and_partial_ai_comments_are_labeled_local()
    {
        var browser = new Browser();
        var unknownOnly = true;
        var handler = new Handler((_, _) => Task.FromResult(Success(unknownOnly)));
        using var http = new HttpClient(handler);
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IJSRuntime>(browser);
        services.AddSingleton<NavigationManager>(new Navigation());
        services.AddSingleton(http);
        services.AddNaughtyCommitsServices();
        services.AddScoped<IGitHubCommitService, GitHub>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<CaptureHome>();
            var home = CaptureHome.Current!;
            var initial = root.ToHtmlString();
            Assert.Contains("Save key &amp; enable AI", initial);
            Assert.DoesNotContain("Key connected", initial);
            Set(home, "username", "example");
            await Invoke(home, "SubmitAsync");
            Assert.True(((AuditReport)Get(home, "report")!).Verdict.IsFallback);
            Assert.Equal(0, handler.Count);
            Set(home, "apiKeyInput", "test-only-placeholder");
            await Invoke(home, "SaveKeyAsync");
            Assert.True((bool)Get(home, "useAi")!);
            Assert.Contains("not yet validated", (string)Get(home, "settingsNotice")!);
            Assert.Equal(0, handler.Count);
            await Invoke(home, "SubmitAsync");
            await home.RenderAsync();
            var html = root.ToHtmlString();
            Assert.Contains("Key stored", html);
            Assert.Contains("AI comments: Krampus 0/3; Santa 0/3", html);
            Assert.Contains("Local rules-based comment", html);
            Assert.DoesNotContain("Live AI comment", html);
            Assert.Equal(1, handler.Count);
            Assert.True((bool)Get(home, "fromCache")!);
            unknownOnly = false;
            await Invoke(home, "SubmitAsync");
            await home.RenderAsync();
            html = root.ToHtmlString();
            Assert.Contains("Routes need a map.", html);
            Assert.Contains("A winter chronicle.", html);
            Assert.Contains("A bell with purpose.", html);
            Assert.DoesNotContain("Local rules-based comment", html);
            Assert.Equal(2, handler.Count);
            Assert.Equal(1, ((GitHub)provider.GetRequiredService<IGitHubCommitService>()).Count);
        });
    }

    [Fact]
    public async Task Home_renders_three_live_comments_after_one_corrective_truncation_retry()
    {
        var browser = new Browser();
        var attempts = 0;
        var handler = new Handler((_, _) => Task.FromResult(++attempts == 1
            ? new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"finish_reason":"length","message":{"content":null}}]}""")
            }
            : Success()));
        using var http = new HttpClient(handler);
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IJSRuntime>(browser);
        services.AddSingleton<NavigationManager>(new Navigation());
        services.AddSingleton(http);
        services.AddNaughtyCommitsServices();
        services.AddScoped<IGitHubCommitService, GitHub>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<CaptureHome>();
            var home = CaptureHome.Current!;
            Set(home, "apiKeyInput", "test-only-placeholder");
            await Invoke(home, "SaveKeyAsync");
            Set(home, "username", "example");
            await Invoke(home, "SubmitAsync");
            await home.RenderAsync();
            var html = root.ToHtmlString();
            Assert.Equal(2, handler.Count);
            Assert.Equal(3, html.Split("Live AI comment").Length - 1);
            Assert.DoesNotContain("Local rules-based comment", html);
            Assert.Contains("Routes need a map.", html);
            Assert.Contains("A winter chronicle.", html);
            Assert.Contains("A bell with purpose.", html);
            Assert.Equal(1, ((GitHub)provider.GetRequiredService<IGitHubCommitService>()).Count);
        });
    }

    private static async Task<RoastVerdict> EnabledRoast(Handler handler)
    {
        var browser = new Browser();
        using var http = new HttpClient(handler);
        await using var auth = new AuthSettingsService(browser, new Navigation(), http);
        await auth.SetApiKeyAsync("test-only-placeholder");
        return await new RoastService(http, auth).RoastAsync("example", new CommitScoringService().Score(Commits));
    }

    private static HttpResponseMessage Success(bool unknownOnly = false) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new
        {
            choices = new[]
            {
                new { message = new { content = JsonSerializer.Serialize(new
                {
                    roast = "Three parcels, each with a different bell.",
                    penance = "Keep the labels clear.",
                    worst = unknownOnly
                        ? new[] { new { commitId = "unknown", comment = "Not your parcel." } }
                        : new[]
                        {
                            new { commitId = "test/repo:c", comment = "A bell with purpose." },
                            new { commitId = "test/repo:a", comment = "Routes need a map." },
                            new { commitId = "test/repo:b", comment = "A winter chronicle." }
                        }
                }) } }
            }
        }))
    };

    private static void AssertBudget(RoastVerdict verdict, AuditScore score)
    {
        var comments = score.WorstCommits.Select(c => verdict.CommitComments?.FirstOrDefault(v => v.CommitId == c.Commit.Id)?.Comment ?? c.Comment);
        Assert.All(comments, c => Assert.InRange(c.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length, 1, 15));
        Assert.True(string.Join(" ", new[] { verdict.Roast, verdict.Penance }.Concat(comments))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 120);
    }

    private static readonly BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object? Get(Home home, string name) => typeof(Home).GetField(name, PrivateInstance)!.GetValue(home);
    private static void Set(Home home, string name, object value) => typeof(Home).GetField(name, PrivateInstance)!.SetValue(home, value);
    private static Task Invoke(Home home, string name) => (Task)typeof(Home).GetMethod(name, PrivateInstance)!.Invoke(home, null)!;

    public sealed class CaptureHome : Home
    {
        public static CaptureHome? Current;
        protected override async Task OnInitializedAsync() { Current = this; await base.OnInitializedAsync(); }
        public Task RenderAsync() => InvokeAsync(StateHasChanged);
    }

    private sealed class GitHub : IGitHubCommitService
    {
        public int Count;
        public Task<RandomUserResult> GetRandomUserAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("This test must not pick a random user.");
        public Task<CommitFetchResult> GetCommitsAsync(string username, CancellationToken cancellationToken = default)
        {
            Count++;
            return Task.FromResult(new CommitFetchResult(Commits, CommitSource.Search));
        }
    }

    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("https://example.test/naughty-commits/", "https://example.test/naughty-commits/");
        protected override void NavigateToCore(string uri, bool forceLoad) => throw new NotSupportedException();
    }

    private sealed class Browser : IJSRuntime, IJSObjectReference
    {
        private string? key, settings;
        public AuthSettingsService.AuthCallback Callback { get; set; } = new(null, null, null);
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => InvokeAsync<T>(identifier, default, args);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            cancellationToken.ThrowIfCancellationRequested();
            object? result = identifier switch
            {
                "import" => this,
                "getKey" => key,
                "getSettings" => settings,
                "consumeCallback" => Callback,
                _ => null
            };
            if (identifier == "setKey") key = (string?)args![0];
            if (identifier == "setSettings") settings = (string?)args![0];
            return ValueTask.FromResult(result is null ? default! : (T)result);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Count;
        public string? LastModel;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            Assert.Equal("https://openrouter.ai/api/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            LastModel = body.RootElement.GetProperty("model").GetString();
            Assert.True(LastModel == "openrouter/free" || LastModel!.EndsWith(":free", StringComparison.Ordinal));
            Assert.DoesNotContain("test-only-placeholder", body.RootElement.GetProperty("messages").GetRawText());
            Assert.Contains(body.RootElement.GetProperty("max_tokens").GetInt32(), new[] { 2048, 4096 });
            Assert.False(body.RootElement.GetProperty("reasoning").GetProperty("enabled").GetBoolean());
            Assert.False(body.RootElement.GetProperty("reasoning").TryGetProperty("effort", out _));
            Assert.True(body.RootElement.GetProperty("reasoning").GetProperty("exclude").GetBoolean());
            using var evidence = JsonDocument.Parse(body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            Assert.Equal(3, evidence.RootElement.GetProperty("commits").GetArrayLength());
            return await respond(request, cancellationToken);
        }
    }
}
