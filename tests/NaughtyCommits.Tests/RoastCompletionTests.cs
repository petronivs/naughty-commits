using System.Net;
using System.Text.Json;
using NaughtyCommits.Interfaces;
using NaughtyCommits.Models;
using NaughtyCommits.Services;
using Xunit;

namespace NaughtyCommits.Tests;

public sealed class RoastCompletionTests
{
    private static readonly AuditScore Score = new CommitScoringService().Score(
    [
        ScoringTests.Commit("Update delivery routes", "a"),
        ScoringTests.Commit("Document winter fallback", "b"),
        ScoringTests.Commit("Refactor the bell service", "c")
    ]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Length_null_or_partial_json_receives_one_corrective_retry_and_three_known_comments(bool partial)
    {
        var handler = new Handler((attempt, _) => Task.FromResult(attempt == 1
            ? Length(partial ? """{"roast":"DO-NOT-REUSE-PARTIAL""" : null) : Success()));
        var result = await new RoastService(new HttpClient(handler), new Auth()).RoastAsync("example", Score);
        Assert.False(result.IsFallback);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(3, result.CommitComments!.Count);
        Assert.All(result.CommitComments, comment => Assert.Contains(Score.WorstCommits, c => c.Commit.Id == comment.CommitId));
        Assert.Equal(3, result.CommitComments.Select(c => c.Comment).Distinct().Count());
        Assert.DoesNotContain("DO-NOT-REUSE-PARTIAL", handler.Requests[1].GetProperty("messages").GetRawText());
        Assert.Equal(2048, handler.Requests[0].GetProperty("max_tokens").GetInt32());
        Assert.Equal(4096, handler.Requests[1].GetProperty("max_tokens").GetInt32());
        Assert.Contains("previous attempt was truncated", handler.Requests[1].GetProperty("messages")[0].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Two_length_responses_stop_at_two_and_report_output_limit()
    {
        var handler = new Handler((_, _) => Task.FromResult(Length(null)));
        var result = await new RoastService(new HttpClient(handler), new Auth()).RoastAsync("example", Score);
        Assert.True(result.IsFallback);
        Assert.Contains("limit", result.Roast);
        Assert.Contains("two attempts", result.Roast);
        Assert.Equal(2, handler.Requests.Count);
        AssertBudget(result);
    }

    [Fact]
    public async Task Malformed_json_then_length_share_the_same_two_attempt_limit()
    {
        var handler = new Handler((attempt, _) => Task.FromResult(attempt == 1
            ? Envelope("not JSON", "stop") : Length(null)));
        var result = await new RoastService(new HttpClient(handler), new Auth()).RoastAsync("example", Score);
        Assert.True(result.IsFallback);
        Assert.Contains("limit", result.Roast);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Length_then_rate_limit_returns_rate_limit_without_third_request()
    {
        var handler = new Handler((attempt, _) => Task.FromResult(attempt == 1
            ? Length(null) : new HttpResponseMessage(HttpStatusCode.TooManyRequests)));
        var result = await new RoastService(new HttpClient(handler), new Auth()).RoastAsync("example", Score);
        Assert.True(result.IsFallback);
        Assert.Contains("HTTP 429", result.Roast);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Corrective_attempt_uses_remaining_shared_25_seconds_not_a_fresh_deadline()
    {
        var clock = new Clock();
        var handler = new Handler((attempt, token) =>
        {
            clock.Advance(TimeSpan.FromSeconds(attempt == 1 ? 20 : 6));
            if (attempt == 1) return Task.FromResult(Length(null));
            return token.IsCancellationRequested ? Task.FromCanceled<HttpResponseMessage>(token) : Task.FromResult(Success());
        });
        var result = await new RoastService(new HttpClient(handler), new Auth(), clock).RoastAsync("example", Score);
        Assert.True(result.IsFallback);
        Assert.Contains("25-second deadline", result.Roast);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(TimeSpan.FromSeconds(25), Assert.Single(clock.InitialDueTimes));
    }

    [Fact]
    public async Task Both_attempts_require_supported_strict_schema_exact_ids_and_disable_optional_reasoning()
    {
        var handler = new Handler((attempt, _) => Task.FromResult(attempt == 1 ? Length(null) : Success()));
        await new RoastService(new HttpClient(handler), new Auth()).RoastAsync("example", Score);
        Assert.Equal(2, handler.Requests.Count);
        foreach (var request in handler.Requests)
        {
            Assert.Equal("openrouter/free", request.GetProperty("model").GetString());
            Assert.False(request.GetProperty("reasoning").GetProperty("enabled").GetBoolean());
            Assert.False(request.GetProperty("reasoning").TryGetProperty("effort", out _));
            Assert.True(request.GetProperty("provider").GetProperty("require_parameters").GetBoolean());
            Assert.Equal("json_schema", request.GetProperty("response_format").GetProperty("type").GetString());
            var schema = request.GetProperty("response_format").GetProperty("json_schema");
            Assert.True(schema.GetProperty("strict").GetBoolean());
            var worst = schema.GetProperty("schema").GetProperty("properties").GetProperty("worst");
            Assert.Equal(3, worst.GetProperty("minItems").GetInt32());
            Assert.Equal(3, worst.GetProperty("maxItems").GetInt32());
            Assert.Equal(Score.WorstCommits.Select(c => c.Commit.Id),
                worst.GetProperty("items").GetProperty("properties").GetProperty("commitId")
                    .GetProperty("enum").EnumerateArray().Select(id => id.GetString()));
            Assert.DoesNotContain("test-only-placeholder", request.GetProperty("messages").GetRawText());
        }
    }

    private static void AssertBudget(RoastVerdict result) => Assert.True(
        string.Join(" ", new[] { result.Roast, result.Penance }.Concat(result.CommitComments!.Select(c => c.Comment)))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 120);

    private static HttpResponseMessage Length(string? content) => Envelope(content, "length");
    private static HttpResponseMessage Success() => Envelope("""
        {"roast":"Three parcels, three different bells.","penance":"Keep the labels clear.","worst":[
        {"commitId":"test/repo:a","comment":"A map for the routes."},
        {"commitId":"test/repo:b","comment":"A winter chronicle."},
        {"commitId":"test/repo:c","comment":"A bell with purpose."}]}
        """, "stop");
    private static HttpResponseMessage Envelope(string? content, string finish) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new
        {
            choices = new[] { new { finish_reason = finish, message = new { content } } }
        }))
    };

    private sealed class Handler(Func<int, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<JsonElement> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://openrouter.ai/api/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            Assert.Equal("test-only-placeholder", request.Headers.Authorization.Parameter);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Requests.Add(json.RootElement.Clone());
            return await respond(Requests.Count, cancellationToken);
        }
    }

    private sealed class Auth : IAuthSettingsService
    {
        public Task<AuditSettings> GetSettingsAsync(CancellationToken cancellationToken = default) => Task.FromResult(new AuditSettings(true));
        public Task<string?> GetApiKeyAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>("test-only-placeholder");
        public Task SaveSettingsAsync(AuditSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SetApiKeyAsync(string? apiKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthResult> StartSignInAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthResult> CompleteSignInAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Clock : TimeProvider
    {
        private TimeSpan elapsed;
        private readonly List<Timer> timers = [];
        public List<TimeSpan> InitialDueTimes { get; } = [];
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            InitialDueTimes.Add(dueTime);
            var timer = new Timer(this, callback, state, elapsed + dueTime);
            timers.Add(timer);
            return timer;
        }
        public void Advance(TimeSpan amount)
        {
            elapsed += amount;
            foreach (var timer in timers.ToArray()) timer.Fire(elapsed);
        }
        private sealed class Timer(Clock owner, TimerCallback callback, object? state, TimeSpan due) : ITimer
        {
            private bool disposed;
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (disposed) return false;
                due = owner.elapsed + dueTime;
                return true;
            }
            public void Fire(TimeSpan now)
            {
                if (disposed || due > now) return;
                disposed = true;
                callback(state);
            }
            public void Dispose() => disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
