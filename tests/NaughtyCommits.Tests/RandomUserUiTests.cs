using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using NaughtyCommits.Interfaces;
using NaughtyCommits.Models;
using NaughtyCommits.Pages;
using NaughtyCommits.Services;
using Xunit;

namespace NaughtyCommits.Tests;

public sealed class RandomUserUiTests
{
    [Fact]
    public async Task Both_voices_render_original_numeric_scores_and_label_each_partial_santa_fallback()
    {
        var traffic = new Traffic();
        await WithHome(traffic, async (home, root) =>
        {
            var score = new CommitScoringService().Score([
                ScoringTests.Commit("fix", "bad"), ScoringTests.Commit("Update routes", "mid"),
                ScoringTests.Commit("docs: winter ledger", "nice")]);
            var verdict = new RoastVerdict("Krampus speaks.", "Label parcels.", false,
                score.WorstCommits.Select(c => new RoastCommitComment(c.Commit.Id, "Krampus evidence.")).ToArray(),
                score.BestCommits.Select(c => new RoastCommitComment(c.Commit.Id, "Santa evidence.")).ToArray());
            var report = new AuditReport("example", score, verdict, DateTimeOffset.UtcNow, CommitSource.Search);
            Set(home, "report", report);
            await home.RenderAsync();
            var html = root.ToHtmlString();
            Assert.Equal(6, System.Text.RegularExpressions.Regex.Matches(html, "class=\"commit-score\"").Count);
            foreach (var points in new[] { 55, 10, 0 })
            {
                Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(html, $"Naughty score: {points}/100").Count);
                Assert.Contains($"aria-label=\"Naughty score: {points} out of 100\"", html);
            }
            Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(html, "Live AI Santa comment").Count);
            Assert.DoesNotContain("Local rules-based Santa comment", html);
            Set(home, "report", report with { Verdict = verdict with { BestCommitComments = verdict.BestCommitComments!.Take(1).ToArray() } });
            await home.RenderAsync();
            html = root.ToHtmlString();
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "Live AI Santa comment"));
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(html, "Local rules-based Santa comment").Count);
            Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(html, "Live AI comment").Count);
            Assert.Contains("AI comments: Krampus 3/3; Santa 1/3", html);
            Assert.Equal(0, traffic.Searches);
            Assert.Equal(0, traffic.AiRequests);
        });
    }

    [Fact]
    public async Task Santa_renders_same_sample_as_plain_text_without_extra_requests()
    {
        var traffic = new Traffic();
        await WithHome(traffic, async (home, root) =>
        {
            Set(home, "username", "test-user");
            await Invoke(home, "SubmitAsync");
            var report = Assert.IsType<AuditReport>(Get(home, "report"));
            Assert.Single(report.Score.BestCommits);
            await home.RenderAsync();
            var html = root.ToHtmlString();
            Assert.Contains("Santa’s rebuttal", WebUtility.HtmlDecode(html));
            Assert.Contains("Local rules-based Santa comment", html);
            Assert.Contains("same sample, not the whole account", html);
            Assert.Contains("santa-card", html);
            Assert.Equal(1, traffic.Searches);
            Assert.Equal(0, traffic.AiRequests);
            var malicious = ScoringTests.Commit("<img src=x onerror=alert(1)>", "unsafe") with { Url = "javascript:alert(1)" };
            Set(home, "report", report with { Score = new CommitScoringService().Score([malicious]) });
            await home.RenderAsync();
            html = root.ToHtmlString();
            Assert.Contains("&lt;img src=x onerror=alert(1)&gt;", html);
            Assert.DoesNotContain("<img src=x", html);
            Assert.DoesNotContain("href=\"javascript:", html);
            Set(home, "report", report with { Score = new CommitScoringService().Score([]) });
            await home.RenderAsync();
            Assert.Contains("No eligible non-merge messages for Santa", root.ToHtmlString());
        });
    }

    [Fact]
    public async Task Picker_fills_input_without_audit_or_AI_even_when_AI_is_enabled()
    {
        var traffic = new Traffic();
        await WithHome(traffic, async (home, root) =>
        {
            await Invoke(home, "PickRandomUserAsync");
            await home.RenderAsync();
            var html = root.ToHtmlString();
            Assert.Equal("drawn-user", Get(home, "username"));
            Assert.Contains("value=\"drawn-user\"", html);
            Assert.Contains("No audit has run", html);
            Assert.Contains("You choose whether to audit", html);
            Assert.Null(Get(home, "report"));
            Assert.True((bool)Get(home, "focusUsername")!);
            Assert.Equal(1, traffic.Picks);
            Assert.Equal(0, traffic.Searches);
            Assert.Equal(0, traffic.AiRequests);
        }, enableAi: true);
    }

    [Fact]
    public async Task Chosen_user_can_be_audited_explicitly_and_session_evidence_cache_survives_picker()
    {
        var traffic = new Traffic();
        await WithHome(traffic, async (home, root) =>
        {
            await Invoke(home, "PickRandomUserAsync");
            Assert.Equal(0, traffic.Searches);
            await Invoke(home, "SubmitAsync");
            var previousReport = Assert.IsType<AuditReport>(Get(home, "report"));
            Assert.Equal("drawn-user", previousReport.Username);
            Assert.Equal(1, traffic.Searches);
            await Invoke(home, "PickRandomUserAsync");
            Assert.Same(previousReport, Get(home, "report"));
            Assert.Equal(1, traffic.Searches);
            await Invoke(home, "SubmitAsync");
            await home.RenderAsync();
            Assert.True((bool)Get(home, "fromCache")!);
            Assert.Equal(1, traffic.Searches);
            Assert.Equal(0, traffic.AiRequests);
            Assert.Contains("Cached GitHub evidence", root.ToHtmlString());
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Picker_error_preserves_input_and_report_is_accessible_and_leaves_demo_network_free(bool rateLimited)
    {
        var traffic = new Traffic
        {
            Pick = _ => rateLimited
                ? Task.FromResult(Json("{}", HttpStatusCode.TooManyRequests))
                : Task.FromException<HttpResponseMessage>(new HttpRequestException("PRIVATE_DETAIL"))
        };
        await WithHome(traffic, async (home, root) =>
        {
            Set(home, "username", "previous-user");
            await Invoke(home, "DemoAsync");
            var previousReport = Get(home, "report");
            await Invoke(home, "PickRandomUserAsync");
            await home.RenderAsync();
            var html = root.ToHtmlString();
            Assert.Equal("previous-user", Get(home, "username"));
            Assert.Same(previousReport, Get(home, "report"));
            Assert.Contains("role=\"alert\" aria-live=\"assertive\"", html);
            Assert.Contains(rateLimited ? "GitHub has rationed" : "mountain road to GitHub", html);
            Assert.DoesNotContain("PRIVATE_DETAIL", html);
            Assert.Contains("Draw another GitHub user", html);
            Assert.DoesNotContain("disabled", Button(html, "Try a demo sinner"));
            Assert.Equal(0, traffic.Searches);
            Assert.Equal(0, traffic.AiRequests);
            await Invoke(home, "DemoAsync");
            await home.RenderAsync();
            Assert.Null(Get(home, "pickerError"));
            Assert.Equal(CommitSource.Demo, Assert.IsType<AuditReport>(Get(home, "report")).Source);
            Assert.Equal(1, traffic.Picks);
            Assert.Equal(0, traffic.Searches);
            Assert.Equal(0, traffic.AiRequests);
        }, enableAi: true);
    }

    [Fact]
    public async Task Picker_busy_state_blocks_duplicate_draws_and_competing_audits()
    {
        var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var traffic = new Traffic { Pick = token => release.Task.WaitAsync(token) };
        await WithHome(traffic, async (home, root) =>
        {
            var picking = Invoke(home, "PickRandomUserAsync");
            try
            {
                await home.RenderAsync();
                var html = root.ToHtmlString();
                Assert.Contains("Drawing from GitHub", html);
                Assert.Contains("aria-busy=\"true\"", html);
                Assert.Contains("role=\"status\" aria-live=\"polite\"", html);
                Assert.Contains("disabled", Button(html, "Drawing from GitHub"));
                Assert.Contains("disabled", Button(html, "Face Krampus"));
                Assert.Contains("disabled", Button(html, "Try a demo sinner"));
                await Invoke(home, "PickRandomUserAsync");
                await Invoke(home, "SubmitAsync");
                await Invoke(home, "DemoAsync");
                Assert.Equal(1, traffic.Picks);
                Assert.Equal(0, traffic.Searches);
                Assert.Equal(0, traffic.AiRequests);
                Assert.Null(Get(home, "report"));
            }
            finally { release.TrySetResult(Json("""[{"type":"User","login":"drawn-user"}]""")); }
            await picking;
            await home.RenderAsync();
            Assert.DoesNotContain("disabled", Button(root.ToHtmlString(), "Random GitHub user"));
        });
    }

    [Fact]
    public async Task Active_audit_blocks_picker_and_finishes_normally()
    {
        var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var traffic = new Traffic { Search = token => release.Task.WaitAsync(token) };
        await WithHome(traffic, async (home, root) =>
        {
            Set(home, "username", "previous-user");
            var auditing = Invoke(home, "SubmitAsync");
            try
            {
                await home.RenderAsync();
                Assert.Contains("disabled", Button(root.ToHtmlString(), "Random GitHub user"));
                await Invoke(home, "PickRandomUserAsync");
                Assert.Equal(0, traffic.Picks);
                Assert.Equal("previous-user", Get(home, "username"));
            }
            finally { release.TrySetResult(CommitResponse()); }
            await auditing;
            Assert.Equal("previous-user", Assert.IsType<AuditReport>(Get(home, "report")).Username);
        });
    }

    [Fact]
    public async Task Query_prefill_does_not_audit_and_is_normalized_only_when_submitted()
    {
        var traffic = new Traffic();
        await WithHome(traffic, async (home, root) =>
        {
            Assert.Equal("@Prefilled-User", Get(home, "username"));
            Assert.Null(Get(home, "report"));
            Assert.Equal(0, traffic.Picks);
            Assert.Equal(0, traffic.Searches);
            Assert.Equal(0, traffic.AiRequests);
            await Invoke(home, "SubmitAsync");
            Assert.Equal("Prefilled-User", Assert.IsType<AuditReport>(Get(home, "report")).Username);
            Assert.Contains("q=author:Prefilled-User&", Assert.Single(traffic.SearchUrls));
        }, prefill: " @Prefilled-User ");
    }

    private static async Task WithHome(Traffic traffic, Func<CaptureHome, HtmlRootComponent, Task> test,
        bool enableAi = false, string? prefill = null)
    {
        using var http = new HttpClient(traffic) { BaseAddress = new("https://example.test/naughty-commits/") };
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IJSRuntime>(new Browser());
        services.AddSingleton<NavigationManager>(new Navigation());
        services.AddSingleton(http);
        services.AddNaughtyCommitsServices();
        services.AddScoped<IAuthSettingsService>(_ => new Auth(enableAi));
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var root = await renderer.RenderComponentAsync<CaptureHome>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { [nameof(Home.Prefill)] = prefill }));
            await test(CaptureHome.Current!, root);
        });
    }

    private static readonly BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object? Get(Home home, string name) => typeof(Home).GetField(name, PrivateInstance)!.GetValue(home);
    private static void Set(Home home, string name, object value) => typeof(Home).GetField(name, PrivateInstance)!.SetValue(home, value);
    private static Task Invoke(Home home, string name) => (Task)typeof(Home).GetMethod(name, PrivateInstance)!.Invoke(home, null)!;
    private static string Button(string html, string text)
    {
        var label = html.IndexOf(text, StringComparison.Ordinal);
        Assert.True(label >= 0, $"Button label not found: {text}");
        var start = html.LastIndexOf("<button", label, StringComparison.Ordinal);
        return html[start..html.IndexOf("</button>", label, StringComparison.Ordinal)];
    }

    public sealed class CaptureHome : Home
    {
        public static CaptureHome? Current;
        protected override async Task OnInitializedAsync() { Current = this; await base.OnInitializedAsync(); }
        public Task RenderAsync() => InvokeAsync(StateHasChanged);
    }

    private sealed class Navigation : NavigationManager
    {
        public Navigation() => Initialize("https://example.test/naughty-commits/", "https://example.test/naughty-commits/");
        protected override void NavigateToCore(string uri, bool forceLoad) => throw new NotSupportedException();
    }

    private sealed class Browser : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => ValueTask.FromResult(default(T)!);
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            ValueTask.FromResult(default(T)!);
    }

    private sealed class Auth(bool enableAi) : IAuthSettingsService
    {
        public Task<AuditSettings> GetSettingsAsync(CancellationToken cancellationToken = default) => Task.FromResult(new AuditSettings(enableAi));
        public Task<string?> GetApiKeyAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(enableAi ? "test-only-placeholder" : null);
        public Task<AuthResult> CompleteSignInAsync(CancellationToken cancellationToken = default) => Task.FromResult(new AuthResult(true));
        public Task SaveSettingsAsync(AuditSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetApiKeyAsync(string? apiKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthResult> StartSignInAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body) };
    private static HttpResponseMessage CommitResponse() => Json("""
        {"items":[{"sha":"abc","html_url":"https://github.com/test/repo/commit/abc",
        "repository":{"full_name":"test/repo"},"parents":[{"sha":"parent"}],
        "commit":{"message":"Document winter parcel delivery","author":{"date":"2026-12-09T12:00:00-06:00"}}}]}
        """);

    private sealed class Traffic : HttpMessageHandler
    {
        public int Picks, Searches, AiRequests;
        public List<string> SearchUrls { get; } = [];
        public Func<CancellationToken, Task<HttpResponseMessage>> Pick { get; init; } =
            _ => Task.FromResult(Json("""[{"type":"User","login":"drawn-user"}]"""));
        public Func<CancellationToken, Task<HttpResponseMessage>> Search { get; init; } =
            _ => Task.FromResult(CommitResponse());

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "api.github.com")
            {
                Assert.Null(request.Headers.Authorization);
                if (uri.AbsolutePath == "/users") { Picks++; return Pick(cancellationToken); }
                Assert.Equal("/search/commits", uri.AbsolutePath);
                Searches++;
                SearchUrls.Add(uri.AbsoluteUri);
                return Search(cancellationToken);
            }
            Assert.Equal("openrouter.ai", uri.Host);
            AiRequests++;
            return Task.FromResult(Json("{}", HttpStatusCode.Unauthorized));
        }
    }
}
